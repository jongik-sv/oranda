using System;
using System.Linq;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Oranda.App.Features.Ai.Chat;
using Oranda.Core.Ai.Access;
using Oranda.Core.Ai.Contracts;
using Oranda.Core.Ai.Gate;
using Oranda.Core.Ai.Wiki;
using Oranda.Language.Ai.Wiki;

namespace Oranda.App.Features.Ai.Tuning;

/// <summary>위키 한 차례 준비: 보내도 되는지 확인하고, 실을 편집기 SQL 을 골라 가린 뒤 요청을 만든다.</summary>
public sealed partial class AiTuningFlow
{
    /// <summary>
    /// 위키 한 차례를 보내도 되는지 확인하고 요청을 만든다. 보내면 안 되면 사유를 남기고 null.
    /// 가리는 대화(운영·가림 설정)에서는 편집기 문장을 값을 가려 넣고(설계 결정 1, 사용자 문제 제보 2026-12-11), 닫힌 대화(닫힌 운영 접속에 묶인 탭·접속을 알 수 없음)에서는 넣지 않는다.
    /// 같은 대화·접속·위키의 다음 보내기는 앞 세션을 이어 이어 묻기 틀로 보낸다(설계 결정 13).
    /// </summary>
    private async Task<WikiTurn?> PrepareWikiAsync(ChatFollowUp followUp, AiWikiEntry wiki, AiGeneralScope scope, AiGeneralScope asked, int generation, CancellationToken ct)
    {
        // 이미지도 일반 대화와 같은 한도·확인으로 보낸다(사용자 요청 2026-12-11: 위키에도 이미지). 형식·크기는 붙일 때 정규화가 맞춘다.
        if (followUp.Images.Count > AiImageNormalizer.MaxCount)
        {
            chat.AddAssistantText(string.Create(CultureInfo.CurrentCulture, $"이미지는 한 번에 {AiImageNormalizer.MaxCount}장까지 보낼 수 있습니다."));
            return null;
        }

        // 파일도 받는다(사용자 요청 2026-12-11): 실행기가 이 실행 전용 임시 폴더에 쓰고 Read 로 읽게 한다(PDF 포함, 위키는 늘 Claude Code 다).
        if (followUp.Files.Count > AiFileReader.MaxCount)
        {
            chat.AddAssistantText(AiFileText.F(AiFileText.TooMany, AiFileReader.MaxCount));
            return null;
        }

        if (followUp.IsEmpty)
        {
            return null;
        }

        if (wikiRunner is null || wikiConsent is null)
        {
            chat.AddAssistantText(WikiUnavailableText);
            return null;
        }

        if (wiki.Mode == WikiMode.Skill && string.IsNullOrWhiteSpace(wiki.SkillName))
        {
            chat.AddAssistantText(WikiSkillMissingText);
            return null;
        }

        var signature = SignatureOf(scope);
        var accessOff = WikiAccessOff(scope);
        var closed = scope.UnsafeBinding || generalContext is null || accessOff; // 알 수 없거나 AI 허용 「끔」 이면 아무 SQL 도 싣지 않는다(닫힌 쪽, 질문은 간다)

        // 입력한 글·붙인 파일은 가려지지 않고 나간다: 가리는 대화면 일반 대화와 같은 확인을 대화당 한 번 받는다(글·파일 없이 이미지만 보내면 묻지 않는다).
        var context = scope.Context ?? new AiContext(null, null, AiAccessLevel.Off);
        var route = CurrentTarget(AiCommandTiers.General);
        // 확인 창이 접속 이름을 보이지 못하면(닫아야 하는 묶임) 그 확인은 그 접속의 확인이 아니다: 앱 차례와 같은 규칙(TextConfirmationFor, 읽은 그대로의 범위 asked 로).
        var (confirmContext, confirmSignature) = TextConfirmationFor(asked, context, route, generation);
        if (scope.Masking && (!string.IsNullOrWhiteSpace(followUp.Text) || followUp.Files.Count > 0) && !await ConfirmTextAsync(confirmContext, route, confirmSignature, generation, ct).ConfigureAwait(true))
        {
            return null;
        }

        if (!await wikiConsent.EnsureConsentAsync(wiki, ct).ConfigureAwait(true))
        {
            chat.AddAssistantText(WikiConsentRefusedText);
            return null;
        }

        // 이미지도 가려지지 않는다: 일반 대화와 같은 이미지 확인(가리는 대화)과 감사 기록. 위키 확인 뒤에 둬 보내지 않은 차례가 감사에 남지 않게 한다.
        if (followUp.Images.Count > 0 && !await ConfirmAndAuditImagesAsync(followUp, route, context, scope.Masking, ct).ConfigureAwait(true))
        {
            return null;
        }

        // 확인을 기다리는 사이 대화·위키·보낼 곳이 바뀌었으면 보내지 않는다(확인한 위키와 다른 곳으로 나가지 않게).
        // 같은 위키(id)면 확인 중에 고친 항목(다시 고른 방식·스킬·index 파일)을 다시 읽어 쓴다.
        // 개인·참고 위키 목록은 확인 뒤의 지금 범위를 쓴다(확인 중에 켜고 끈 업무가 남지 않게).
        if (generation != chat.ConversationGeneration || IsRunning || ActiveWiki(scope.ConnectionId) is not { } plan || plan.Run.Id != wiki.Id)
        {
            return null;
        }

        wiki = plan.Run;
        if (wiki.Mode == WikiMode.Skill && string.IsNullOrWhiteSpace(wiki.SkillName))
        {
            chat.AddAssistantText(WikiSkillMissingText);
            return null;
        }

        // 같은 대화·위키·접속이면 앞 세션을 잇는다(설계 결정 13): 스킬 호출·위키 읽기 절차는 세션에 있으므로 이어 묻기 틀(글 + Oranda 정보)만 보낸다.
        // 되물음에 답할 때도 같은 틀이다(사용자 결정 2026-12-11: 위키는 보낼 때마다 지금 편집기 SQL 을 본다).
        var session = _wikiSession is { } kept && SameWiki(kept.Wiki, wiki) && kept.Generation == generation && kept.Signature == signature ? kept : null;
        if (session is null)
        {
            _wikiSession = null;
        }

        var lastTab = _wikiLastTab is { } last && last.Generation == generation && last.Signature == signature ? last : null;
        var sent = WikiEditorSqlFor(scope, closed, lastTab);
        if (accessOff)
        {
            ShowScopeLine(generation, tools: false, WikiAccessOffText, null); // 일반 대화의 범위 줄과 같은 자리·같은 「바뀔 때만」
        }
        LiteralVault? vault = null;
        WikiPromptMask? mask = null;
        if (!closed && scope.Masking)
        {
            // 붙인 글 파일의 :v1 꼴도 접두 고르기·겹침에 넣는다(답에 되풀이돼도 자리표시로 되돌려지지 않게).
            var fileTexts = string.Join("\n", followUp.FileAttachments.Where(f => f.Text is not null).Select(f => f.Text));
            (sent, vault, mask, var fresh) = MaskWikiSql(sent, session?.Vault, fileTexts);
            if (fresh && session is not null)
            {
                session = null; // 사전을 새로 만들었다(새 SQL 의 진짜 바인드가 앞 사전의 자리표시와 겹침 등): 앞 자리표시와 헷갈리지 않게 새 세션으로
                _wikiSession = null;
            }
        }

        var question = WikiQuestionOf(followUp);
        var personalOnly = plan.DefaultArea is { } area && WikiNames.SameFolder(area.SqlFolder, plan.Run.Folder); // 「내 SQL 위키만」: 따를 팀 위키가 없다
        var input = new WikiPromptInput(
            wiki.Mode, wiki.SkillName, question, scope.Dbms?.ToString(), scope.Schema, sent.EditorSql, IndexPath: wiki.IndexPath, EditorWholeDocument: sent.Whole, LastWikiTab: sent.LastTab,
            Masked: mask, ImageCount: followUp.Images.Count,
            Personal: plan.Personal.Count == 0 ? null : plan.Personal, References: plan.References.Count == 0 ? null : plan.References,
            PersonalOnly: personalOnly,
            AppTools: true); // 대화 차례는 앱 도구를 붙여 보낸다(설계 2026-12-18 wiki-app-tools §B, 실행기가 다리·orandactl 이 없으면 붙이지 않는다)
        var prompt = session is null ? WikiPrompt.Build(input) : WikiPrompt.BuildFollowUp(input);

        var seconds = settings?.Invoke()?.Wiki.TimeoutSeconds is int configured and > 0 ? configured : AiWikiSettings.DefaultTimeoutSeconds;
        var request = new WikiRunRequest(
            wiki.Folder, wiki.Mode, prompt, session?.SessionId, TimeSpan.FromSeconds(seconds), wiki.Agent,
            followUp.Images.Count == 0 ? null : [.. followUp.Images.Select(i => i.Attachment)],
            followUp.Files.Count == 0 ? null : followUp.FileAttachments,
            ReadDirectories: plan.ReadDirectories.Count == 0 ? null : plan.ReadDirectories); // 비면 실행 인자는 지금 그대로
        return new WikiTurn(wiki, request, generation, signature, scope.SqlDocumentActive)
        {
            ConnectionId = scope.ConnectionId,
            AskedQuestion = session?.AskedQuestion,
            OtherWikis = [.. plan.Personal, .. plan.References],
            LastTab = lastTab,
            BasedOn = sent.BasedOn,
            Vault = vault,
            SourceTabId = sent.SourceTabId,
            Context = context,
        };
    }

    /// <summary>
    /// 가리는 대화: 실을 SQL(편집기·직전 위키 탭)의 값(가림 설정에 따라 주석도)을 일반 대화·튜닝과 같은 가림(<see cref="ISqlLiteralMasker"/>)으로 바꾼다.
    /// 사전은 이어 가는 세션의 것을 다시 쓰고(앞 차례 답의 자리표시도 되돌리게), 없거나 새 SQL 의 진짜 바인드가 그 접두와 겹치면 새로 만든다(<c>Fresh</c> 참).
    /// 가림 기능이 없으면 아무 SQL 도 싣지 않고, 가리지 못한 블록은 빼고 알린다(원래 글을 싣지 않는다). 실은 SQL 이 있으면 프롬프트의 자리표시 안내도 돌려준다.
    /// </summary>
    private (WikiEditorSql Sent, LiteralVault? Vault, WikiPromptMask? Mask, bool Fresh) MaskWikiSql(WikiEditorSql sent, LiteralVault? kept, string? attachedText = null)
    {
        if (masker is null)
        {
            TraceWikiSql("masker-missing");
            return (default, kept, null, false);
        }

        var texts = string.Join("\n", new[] { sent.EditorSql, sent.LastTab?.Sql, attachedText }.Where(t => !string.IsNullOrEmpty(t)));
        var fresh = kept is null || CollidesWithPrefix(texts, kept);
        LiteralVault vault;
        try
        {
            vault = fresh ? masker.CreateVault(texts, MaskCommentsSetting) : kept!;
        }
#pragma warning disable CA1031 // 사전을 못 만들면 값을 가릴 수 없다: SQL 을 싣지 않는다.
        catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
        {
            TraceWikiSql("mask-failed");
            return (default, null, null, true);
        }

        var failed = false;
        var editorSql = sent.EditorSql is { } raw ? MaskOne(raw) : null;
        var tab = sent.LastTab is { } last && MaskOne(last.Sql) is { } maskedTab ? last with { Sql = maskedTab } : null;
        if (failed)
        {
            TraceWikiSql("mask-failed");
            chat.AddAssistantText(WikiMaskFailedText);
        }

        var source = editorSql is not null || tab is { IsEditor: true } ? sent.SourceTabId : null; // 싣지 못한 편집기 탭은 원래 탭이 아니다
        var masked = new WikiEditorSql(editorSql, editorSql is not null && sent.Whole, tab, editorSql is not null ? sent.BasedOn : tab?.Title, source);
        var mask = editorSql is null && tab is null
            ? null
            : new WikiPromptMask(
                vault.Placeholder(1),
                vault.CommentCount > 0 ? LiteralVault.CommentPlaceholder(1, lineComment: false) + "·" + LiteralVault.CommentPlaceholder(1, lineComment: true) : null);
        return (masked, vault, mask, fresh);

        string? MaskOne(string sql)
        {
            try
            {
                var result = masker.Mask(sql, vault);
                if (result.Succeeded)
                {
                    vault.RememberStatement(result.Text, sql);
                    return result.Text;
                }
            }
#pragma warning disable CA1031 // 가림 구현의 어떤 실패든 원래 글을 보내는 쪽으로 이어지면 안 된다: 그 블록을 뺀다.
            catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
            {
            }

            failed = true;
            return null;
        }
    }

    /// <summary>
    /// 프롬프트에 실을 편집기 SQL(설계 결정 1·13, 가리기 전 원래 글). 닫힌 대화(접속을 알 수 없음·닫힌 운영 접속에 묶인 탭)면 아무것도 싣지 않는다.
    /// 가리는 대화면 부른 쪽이 이 글을 가린다(<see cref="MaskWikiSql"/>).
    /// <list type="bullet">
    /// <item>직전 위키 탭: 이 대화에서 위키가 연 탭이 아직 열려 있고 그 탭의 접속이 지금 접속과 같으면 지금 글과 값을 정한 바인드.</item>
    /// <item>지금 편집기: 활성 문서가 이 접속의 SQL 탭이면 캐럿의 문장, 캐럿에 문장이 없으면 글 전체(「문서 전체」). 활성 탭이 직전 위키 탭이면 한 번만 싣는다.</item>
    /// </list>
    /// 빠뜨린 까닭은 추적 기록에 남긴다(SQL 글은 남기지 않는다): 다음 제보에서 어느 관문이 막았는지 보게.
    /// </summary>
    private WikiEditorSql WikiEditorSqlFor(AiGeneralScope scope, bool closed, WikiLastTab? lastTab)
    {
        if (closed)
        {
            TraceWikiSql(scope.UnsafeBinding ? "unsafe-binding" : WikiAccessOff(scope) ? "ai-access-off" : "no-scope");
            return default;
        }

        WikiPromptTab? tab = null;
        if (lastTab is not null)
        {
            if (wikiTabs?.Snapshot(lastTab.TabId) is not { } snapshot)
            {
                TraceWikiSql("last-wiki-tab-closed");
            }
            else if (snapshot.ConnectionProfileId != scope.ConnectionId)
            {
                TraceWikiSql("last-wiki-tab-connection-mismatch");
            }
            else
            {
                tab = new WikiPromptTab(snapshot.Title, snapshot.Text, snapshot.Binds);
            }
        }

        var document = editor.GetActiveDocument();
        string? reason = null;
        string? sql = null;
        var whole = false;
        var sent = false; // 활성 편집기 탭이 직전 위키 탭이라 그 탭으로 실었다(그 탭이 원래 탭이다, 설계 결정 15)
        if (scope.SqlDocumentActive != true)
        {
            reason = scope.SqlDocumentActive is null ? "sql-document-unknown" : "other-document";
        }
        else if (document is null)
        {
            reason = "no-document";
        }
        else if (document.ConnectionProfileId is { } tabConnection && tabConnection != scope.ConnectionId)
        {
            reason = "connection-mismatch";
        }
        else if (tab is not null && lastTab is not null && document.TabId == lastTab.TabId)
        {
            tab = tab with { IsEditor = true }; // 활성 탭이 직전 위키 탭: 한 번만 싣는다
            sent = true;
        }
        else if (editor.GetCurrentStatement() is { } statement && !string.IsNullOrWhiteSpace(statement.Text))
        {
            sql = statement.Text;
        }
        else if (!string.IsNullOrWhiteSpace(document.Text))
        {
            sql = document.Text; // 캐럿에 문장이 없다(주석 안·빈 줄): 글 전체
            whole = true;
            reason = "no-statement-whole-document";
        }
        else
        {
            reason = "empty-document";
        }

        if (reason is not null)
        {
            TraceWikiSql(reason);
        }

        var source = (sent || sql is not null) && document is { TabId: var id } && id != Guid.Empty ? id : (Guid?)null;
        return new WikiEditorSql(sql, whole, tab, sql is not null ? (document?.Title is { Length: > 0 } title ? title : "SQL") : tab?.Title, source);
    }

    /// <summary>
    /// 이 위키 차례의 접속이 AI 허용 「끔」 이다(일반 대화가 도구를 닫는 판단과 같다): 편집기 SQL·직전 위키 탭을 싣지 않는다.
    /// 접속하지 않은 접속에 묶인 탭(<see cref="AiGeneralScope.Bound"/>)이면 문맥의 「끔」 은 도구를 닫는 자리값이라 그 접속의 실제 수준(<see cref="AiBoundConnection.AccessLevel"/>)을 본다.
    /// 접속이 없으면 거짓.
    /// </summary>
    private static bool WikiAccessOff(AiGeneralScope scope) =>
        scope.Bound is { } bound && bound.Id == scope.ConnectionId
            ? bound.AccessLevel == AiAccessLevel.Off
            : scope.Context is { AccessLevel: AiAccessLevel.Off };

    /// <summary>위키 프롬프트의 편집기 SQL 판단을 추적 기록(<c>logs/oranda-*.log</c>)에 남긴다(SQL 글 없이 까닭만).</summary>
    private static void TraceWikiSql(string reason) => System.Diagnostics.Trace.TraceInformation("[wiki] editor SQL: {0}", reason);
}
