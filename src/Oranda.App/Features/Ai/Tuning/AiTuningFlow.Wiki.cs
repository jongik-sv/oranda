using System;
using System.Collections.Generic;
using System.Linq;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Oranda.App.Features.Ai.Chat;
using Oranda.App.Features.Ai.Wiki;
using Oranda.Core.Ai.Access;
using Oranda.Core.Ai.Contracts;
using Oranda.Core.Ai.Gate;
using Oranda.Core.Ai.Profiles;
using Oranda.Core.Ai.Schemas;
using Oranda.Core.Ai.Wiki;
using Oranda.Core.Extensibility;
using Oranda.Core.Execution;
using Oranda.Core.Language;
using Oranda.Language.Ai.Wiki;
using Oranda.Language.Lexing;

namespace Oranda.App.Features.Ai.Tuning;

/// <summary>
/// 위키로 보내기(설계 2026-12-10-llm-wiki-connection §5·§6·§8·§9): 입력칸의 위키 칩이 켜져 있고 보낼 곳이 Claude Code 이면 일반 대화 대신 이 길로 간다.
/// 위키 폴더에서 에이전트(<see cref="IWikiAgentRunner"/>)를 띄우고, 진행을 대화 창에 흘려 보이고, 답의 SQL 을 새 SQL 탭으로 연다(사용자 결정 2026-12-11).
/// 질문이 조회·실행을 바랐고(<see cref="WikiRunIntent"/>) 답이 조회 한 문장이면 그 탭에서 「문장 실행」 과 같은 길로 바로 실행한다.
/// 일반 대화의 드라이버·도구·이어받기 id(<see cref="AiChatViewModel.ResumeId"/>)는 쓰지 않는다: 위키 세션 id 는 이 흐름이 따로 기억한다.
/// 같은 대화·같은 접속·같은 위키(방식·스킬·index 파일까지)면 답을 받을 때마다 세션을 남겨 다음 보내기가 그 세션을 잇는다(설계 결정 13).
/// 프롬프트에는 지금 편집기 SQL 과 이 대화에서 위키가 마지막으로 연 탭(지금 글·바인드 값)을 싣고, 바인드 값만 바꾼 답은 그 탭에 넣는다.
/// 고친 SQL 을 새 탭에 열 때는 원래 탭의 바인드 값을 이어받는다(설계 결정 15).
/// 가리는 대화면 그 SQL 의 값을 가려 싣고(바인드 값은 이름만), 답의 SQL 은 같은 사전으로 되돌려 탭에 넣는다(설계 결정 1, 사용자 문제 제보 2026-12-11).
/// 보이는 접속이 없어도 활성 SQL 탭이 접속하지 않은 운영 아닌 접속에 묶여 있으면 그 접속(<see cref="AiGeneralScope.Bound"/>)의 위키·DB·스키마·가림을 쓴다.
/// </summary>
public sealed partial class AiTuningFlow
{
    /// <summary>위키 칩이 켜져 있지만 보낼 곳이 Claude Code 가 아닐 때(대화당 한 번).</summary>
    public const string WikiNotClaudeCodeText = "위키는 Claude Code 로만 실행할 수 있어 위키 없이 답합니다. 위키를 쓰려면 AI 모델을 Claude Code 로 바꾸세요.";

    /// <summary>위키 실행기나 확인 창이 없을 때.</summary>
    public const string WikiUnavailableText = "위키를 실행할 수 없어 보내지 않았습니다. 위키 칩을 끄면 위키 없이 답합니다.";

    /// <summary>글 없이 이미지만 붙여 위키로 보낼 때 질문 대신 쓰는 글(사용자 요청 2026-12-11: 위키에도 이미지).</summary>
    public const string WikiImageOnlyQuestion = "첨부한 이미지를 보고 답해 주세요.";

    /// <summary>스킬 방식인데 고른 스킬이 없을 때.</summary>
    public const string WikiSkillMissingText = "이 위키는 스킬 방식인데 고른 스킬이 없습니다. 위키 칩에서 방식을 다시 고르세요.";

    /// <summary>위키 확인을 받지 못했을 때.</summary>
    public const string WikiConsentRefusedText = "위키로 보내도 된다는 확인을 받지 못해 보내지 않았습니다.";

    /// <summary>조회 SQL 을 새 탭에 열었다(실행은 묻지 않았다: 대화 창의 「실행」 카드로 실행한다).</summary>
    public const string WikiOpenedText = "새 탭에 SQL 을 열었습니다. 실행하지 않았습니다(아래 「실행」 으로 실행할 수 있습니다).";

    /// <summary>새 탭에 열고 실행했다.</summary>
    public const string WikiRanText = "새 탭에 SQL 을 열고 실행했습니다.";

    /// <summary>새 탭에 열고 실행하려 했지만 실행이 멈췄다(취소·접속 안 됨·바인드 값 모자람·오류).</summary>
    public const string WikiRunStoppedText = "새 탭에 SQL 을 열었지만 실행하지 못했습니다(취소했거나 바인드 값이 모자라거나 실행할 수 없습니다). 그 탭의 메시지를 보세요.";

    /// <summary>실행을 바랐지만 접속이 없어 열기만 했다.</summary>
    public const string WikiNoConnectionText = "접속이 없어 새 탭에 열기만 했습니다(실행하지 않음). 탭의 접속을 정한 뒤 실행하세요.";

    /// <summary>쓰기 문장(DML 등)은 열기만 한다.</summary>
    public const string WikiWriteOpenedText = "쓰기 문장이라 새 탭에 열기만 했습니다(실행하지 않음).";

    /// <summary>DDL·PL/SQL 은 열기만 한다.</summary>
    public const string WikiDdlOpenedText = "DDL·PL/SQL 문장이라 새 탭에 열기만 했습니다(실행하지 않음).";

    /// <summary>문장이 여럿이면 열기만 한다.</summary>
    public const string WikiMultipleOpenedText = "문장이 여럿이라 새 탭에 열기만 했습니다(실행하지 않음).";

    /// <summary>답에 SQL 블록이 없다.</summary>
    public const string WikiNoSqlText = "답에 SQL 블록이 없어 새 탭을 열지 않았습니다.";

    /// <summary>새 SQL 탭을 열 수 없다(편집기가 없다).</summary>
    public const string WikiNoTabText = "SQL 탭을 열 수 없어 답에만 보입니다. 답의 SQL 을 복사해 쓰세요.";

    /// <summary>새 탭 제목으로 쓰는 질문 글의 최대 길이.</summary>
    public const int WikiTabTitleLength = 24;

    /// <summary>위키가 되물었다.</summary>
    public const string WikiQuestionText = "위키가 되물었습니다. 답을 보내면 같은 위키 세션에서 이어 갑니다.";

    /// <summary>실행을 바랐지만 탭의 접속이 접속되어 있지 않아 열기만 했다(접속 창이 저절로 뜨지 않게).</summary>
    public const string WikiNotConnectedText = "접속되어 있지 않아 새 탭에 열기만 했습니다(실행하지 않음). 접속한 뒤 실행하세요.";

    /// <summary>AI 허용 「끔」 접속의 위키 질문: 편집기·직전 위키 탭 SQL 을 싣지 않고 질문만 보낸다(일반 대화가 도구를 닫는 판단과 같다).</summary>
    public const string WikiAccessOffText = "AI 허용 수준이 「끔」 인 접속이라 편집기 SQL 은 보내지 않고 질문만 위키로 보냅니다.";

    /// <summary>가리는 대화인데 편집기·직전 위키 탭 SQL 의 값을 가리지 못했다(닫히지 않은 문자열 등): 그 SQL 은 빼고 보낸다.</summary>
    public const string WikiMaskFailedText = "SQL 의 값을 가리지 못해(닫히지 않은 문자열 등) 그 SQL 은 빼고 보냈습니다.";

    /// <summary>
    /// 새 탭의 바인드 값을 원래 탭(프롬프트에 SQL 을 실은 편집기 탭·직전 위키 탭)에서 가져왔다(설계 결정 15): {0} = 「이름=값, …」, {1} = 그 탭 제목.
    /// </summary>
    public const string WikiBindsCarriedText = "바인드: {0} (「{1}」 탭에서 가져옴)";

    private WikiSession? _wikiSession; // 이어 갈 위키 세션(설계 결정 13)
    private WikiLastTab? _wikiLastTab; // 이 대화에서 위키가 마지막으로 연 탭(세션이 끊겨도 남는다: 다음 프롬프트에 싣는다)
    private int? _wikiNoticeShown; // 「Claude Code 만」 안내를 보인 대화
    private readonly Func<string, bool> _wikiDirectoryExists = wikiDirectoryExists ?? System.IO.Directory.Exists; // 업무·참고 위키 폴더가 있는가

    /// <summary>
    /// 이어 갈 위키 세션: 답을 받을 때마다 남긴다. 같은 대화·같은 위키(<see cref="SameWiki"/>: 방식·스킬·index 파일까지)·같은 접속·가림 상태
    /// (<c>Signature</c> 가 접속 id 를 담는다)일 때만 잇는다. 새 대화·접속·위키·방식이 바뀌거나 오류·시간 초과·위키를 끄면 버린다.
    /// </summary>
    /// <param name="AskedQuestion">마지막 답이 되물음이었으면 그 전까지의 질문(실행 의도·탭 제목에 쓴다). 아니면 null.</param>
    /// <param name="Vault">가리는 대화의 리터럴 사전(세션을 이으면 같은 사전을 써 앞 차례의 자리표시도 되돌린다, 세션과 함께 버린다). 가리지 않으면 null.</param>
    private sealed record WikiSession(AiWikiEntry Wiki, string SessionId, int Generation, string Signature, string? AskedQuestion, LiteralVault? Vault = null);

    /// <summary>이 대화(<c>Generation</c>)·접속(<c>Signature</c>)에서 위키가 마지막으로 연 탭.</summary>
    private sealed record WikiLastTab(Guid TabId, string Title, int Generation, string Signature);

    /// <summary>준비를 마친 위키 한 차례.</summary>
    private sealed record WikiTurn(AiWikiEntry Wiki, WikiRunRequest Request, int Generation, string Signature, bool? SqlDocumentActive)
    {
        /// <summary>대화가 쓴 접속(새 탭을 이 접속으로 연다). 접속이 없으면 null.</summary>
        public Guid? ConnectionId { get; init; }

        /// <summary>되물음에 답하는 차례면 되물음 전까지의 질문. 아니면 null.</summary>
        public string? AskedQuestion { get; init; }

        /// <summary>이 차례에 읽기로 연 개인 SQL 위키·참고 위키(출처 주석을 채울 때 「이름:경로」 로 적는다). 실행 폴더는 <see cref="AiWikiEntry.Folder"/>.</summary>
        public IReadOnlyList<WikiPromptWiki> OtherWikis { get; init; } = [];

        /// <summary>이 차례에 쓸 수 있는 직전 위키 탭(같은 대화·접속). 없으면 null.</summary>
        public WikiLastTab? LastTab { get; init; }

        /// <summary>프롬프트에 SQL 을 실은 편집기 탭의 제목(새 탭을 열면 「그 탭은 그대로 두었다」 고 알린다). 없으면 null.</summary>
        public string? BasedOn { get; init; }

        /// <summary>
        /// <see cref="ConnectionId"/> 가 지금 접속된 접속이다. 탭이 묶인 접속을 쓰지만 접속하지 않았으면(<see cref="AiGeneralScope.Bound"/>) 거짓:
        /// 스스로 실행하지 않는다(접속·비밀번호 창이 저절로 뜨지 않게).
        /// </summary>
        public bool Connected { get; init; }

        /// <summary>가리는 대화의 리터럴 사전(답의 SQL 을 되돌린다). 가리지 않으면 null.</summary>
        public LiteralVault? Vault { get; init; }

        /// <summary>
        /// 프롬프트에 SQL 을 실은 편집기 탭의 id(보낼 때 잡아 둔다: 실행 중에 다른 탭으로 옮겨도 이 탭이 원래 탭이다, 설계 결정 15).
        /// 고친 SQL 을 새 탭에 열 때 이 탭의 지금 바인드 값을 먼저 이어받는다. 편집기 SQL 을 싣지 않았으면 null.
        /// </summary>
        public Guid? SourceTabId { get; init; }

        /// <summary>이 차례의 대화 문맥(앱 도구 실행 범위를 만든다: 허용 수준은 늘 「끔」 으로 바꾼다). 모르면 null.</summary>
        public AiContext? Context { get; init; }
    }

    /// <summary>프롬프트에 실을 편집기 SQL(<see cref="WikiEditorSqlFor"/>).</summary>
    private readonly record struct WikiEditorSql(string? EditorSql, bool Whole, WikiPromptTab? LastTab, string? BasedOn, Guid? SourceTabId = null);

    /// <summary>원래 탭 하나에서 이어받은 바인드 값(설계 결정 15).</summary>
    private sealed record WikiCarriedBinds(string Title, IReadOnlyList<KeyValuePair<string, string>> Binds);

    /// <summary>위키 실행의 사건에서 이 흐름이 따로 받아 두는 값(세션 id·답 전체 글).</summary>
    private sealed class WikiCapture
    {
        public string? SessionId { get; set; }

        public StringBuilder Streamed { get; } = new();

        public string? Final { get; set; }

        /// <summary>이 차례의 도구 부름과 결과(진단 재료, <see cref="WikiRunDiagnosis"/>).</summary>
        public List<WikiToolTrace> Tools { get; } = [];

        /// <summary>실행이 오류로 끝났으면 그 오류.</summary>
        public AiError? Error { get; set; }
    }

    /// <summary>
    /// 이 접속(<paramref name="connectionId"/>, null = 접속 없음)에서 위키로 보낼지: 칩에서 고른 위키(<see cref="WikiScopePlanner"/>: 주 위키 또는 「내 SQL 위키만」 의 업무 SQL 위키)가 있고
    /// 보낼 곳(일반 대화 등급)이 Claude Code 일 때 그 실행 범위(설계 2026-12-15-wiki-query-register §4).
    /// 위키가 있어도 Claude Code 가 아니면 대화당 한 번 안내하고 null(일반 대화로 간다). 설정을 모르면 null.
    /// </summary>
    private WikiScopePlan? ActiveWiki(Guid? connectionId)
    {
        if (settings?.Invoke() is not { } current || WikiScopePlanner.Plan(current.Wiki, connectionId, _wikiDirectoryExists) is not { } plan)
        {
            return null;
        }

        if (AiActiveProfile.Find(current, AiCommandTiers.General).Kind == AiActiveKind.ClaudeCode)
        {
            return plan;
        }

        if (_wikiNoticeShown != chat.ConversationGeneration)
        {
            _wikiNoticeShown = chat.ConversationGeneration;
            chat.AddAssistantText(WikiNotClaudeCodeText);
        }

        return null;
    }

    /// <summary>위키에 물을 글: 글이 없으면 이미지·파일만 보낸 차례의 대신 쓰는 질문.</summary>
    private static string WikiQuestionOf(ChatFollowUp followUp) =>
        !string.IsNullOrWhiteSpace(followUp.Text) ? followUp.Text
        : followUp.Images.Count > 0 ? WikiImageOnlyQuestion
        : followUp.Files.Count > 0 ? AiFileText.FileOnlyQuestion
        : followUp.Text;

    /// <summary>같은 위키인가(확인 지문은 확인 창이 새로 적을 수 있어 보지 않는다).</summary>
    private static bool SameWiki(AiWikiEntry a, AiWikiEntry b) => a with { ConsentHash = null } == b with { ConsentHash = null };

    /// <summary>
    /// 위키로 보낸다. 접속 정보를 읽어 그 접속에 켠 위키가 없으면(또는 Claude Code 가 아니면) 아무것도 하지 않고 false 를 돌려준다(일반 대화로 간다).
    /// 위키 쪽에서 처리했으면(보냄·거절·되돌림) true.
    /// </summary>
    private async Task<bool> WikiFollowUpAsync(ChatFollowUp followUp, CancellationToken ct)
    {
        if (_preparing)
        {
            chat.AddAssistantText("앞서 보낸 글을 준비하는 중입니다. 끝난 뒤 다시 보내세요.");
            chat.RestoreFollowUp(followUp);
            return true;
        }

        if (IsRunning)
        {
            chat.RestoreFollowUp(followUp);
            return true;
        }

        WikiTurn? turn;
        _preparing = true;
        chat.IsBusy = true; // 준비하는 동안(확인 창) 새 대화로 바뀌지 않게
        try
        {
            try
            {
                var generation = chat.ConversationGeneration;
                var read = generalContext is null ? new AiGeneralScope(null, false) : await generalContext(ct).ConfigureAwait(true);
                var connected = read.ConnectionId is not null;
                var scope = WikiScope(read);
                if (generation != chat.ConversationGeneration)
                {
                    turn = null; // 읽는 사이 대화가 바뀌었다
                }
                else if (ActiveWiki(scope.ConnectionId) is not { } plan)
                {
                    return false; // 이 접속에는 위키가 없다: 일반 대화로
                }
                else
                {
                    _command = null; // 튜닝 없이 보내는 대화다: 앞 명령 대화의 종류가 남지 않게
                    turn = await PrepareWikiAsync(followUp, plan.Run, scope, read, generation, ct).ConfigureAwait(true);
                    turn = turn is null ? null : turn with { Connected = connected };
                }
            }
            catch
            {
                chat.RestoreFollowUp(followUp);
                throw;
            }
            finally
            {
                _preparing = false;
            }

            if (turn is null)
            {
                chat.RestoreFollowUp(followUp);
                return true;
            }

            await RunWikiAsync(turn, followUp, ct).ConfigureAwait(true);
            return true;
        }
        finally
        {
            chat.IsBusy = false;
        }
    }

    /// <summary>
    /// 위키가 쓸 접속 정보: 보이는 접속이 없고 활성 SQL 탭이 접속하지 않은 운영 아닌 접속에 묶여 있으면(<see cref="AiGeneralScope.Bound"/>) 그 접속의 id·이름·환경·가림·DB·스키마를 쓴다
    /// (사용자 문제 제보 2026-12-11: 앱을 다시 연 직후 「DB: 모름 · 접속 스키마: 모름」). 묶인 접속은 SQL 탭에서만 나오므로 활성 문서는 SQL 탭이다.
    /// 닫아야 하는 묶임(운영·찾을 수 없음)은 위키 고르기·새 탭의 접속에만 그 id 를 쓴다(위키 칩이 보이는 위키와 같게): SQL·DB·스키마는 지금처럼 싣지 않는다. 그 밖에는 그대로.
    /// </summary>
    private static AiGeneralScope WikiScope(AiGeneralScope scope) => scope switch
    {
        { ConnectionId: null, UnsafeBinding: false, Bound: { Context: { } context } bound } =>
            scope with { Context = context, Masking = bound.Masking, ConnectionId = bound.Id, SqlDocumentActive = true, Dbms = bound.Dbms, Schema = bound.Schema },
        { ConnectionId: null, UnsafeBinding: true, Bound: { } closed } => scope with { ConnectionId = closed.Id },
        _ => scope,
    };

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

    private async Task RunWikiAsync(WikiTurn turn, ChatFollowUp followUp, CancellationToken ct)
    {
        if (turn.Generation != chat.ConversationGeneration)
        {
            chat.RestoreFollowUp(followUp);
            return;
        }

        // 되물음에 답한 차례면 처음 질문까지 함께 본다(「반품 조회해줘」 → 「기간은?」 → 「지난달」 도 실행을 바란 것이다).
        var said = WikiQuestionOf(followUp); // 이미지·파일만 보낸 차례는 대신 쓰는 질문
        var question = turn.AskedQuestion is { } asked ? asked + "\n" + said : said;
        chat.BeginTurn(followUp.DisplayText, followUp.Images, followUp.Files);
        chat.Apply(new AiModelChosen(WikiHeader(turn.Wiki), AiTier.Main)); // 차례 머리에 작게: 어느 위키·방식으로 찾는지(글 조각이 이 줄에 붙지 않게 답 줄과 따로)

        var capture = new WikiCapture();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _running = cts;
        AgentSession? appSession = null;
        try
        {
            // 앱 도구(설계 2026-12-18 wiki-app-tools §B): 일반 대화의 「끔」 범위와 같은 실행 범위를 이 차례에만 만든다(DB 도구 없음, 앱 도구만).
            // 실행기는 다리·orandactl 이 있을 때만 붙인다. 앱 도구가 만든 카드는 이 실행 동안만 이 대화에 받는다(대화가 바뀌었으면 늦은 카드를 받지 않는다).
            appSession = OffSession(turn.Context ?? new AiContext(null, null, AiAccessLevel.Off), assistant: true);
            using var cards = assistantCards?.Attach(appSession.RunId, chat.AddCard, () => turn.Generation == chat.ConversationGeneration);
            var request = turn.Request with { AppSession = appSession };
            var events = chat.ProblemLog.Watch(wikiRunner!.RunAsync(request, cts.Token), question, turn.Wiki, request, turn.Vault is not null || turn.Signature.EndsWith("|mask", StringComparison.Ordinal), cts.Token); // 문제 보고서 기록(가린 차례: 값 가림)
            chat.DisplayVault = turn.Vault; // 위키 답 글도 이 세션의 사전이 발급한 자리표시만 되돌려 보인다(화면·복사 전용)
            await chat.RunAsync(Relay(events, capture, turn.Request.Timeout, cts.Token), cts.Token).ConfigureAwait(true);
        }
        finally
        {
            _running = null;
            chat.DisplayVault = null;
            chat.ProblemLog.LastChildPath = (wikiRunner as IWikiRunEnvironment)?.LastChildPath ?? chat.ProblemLog.LastChildPath; // 문제 보고서 「실행 환경」 용
            appSession?.Revoke();
        }

        if (capture.Final is not { } answer || turn.Generation != chat.ConversationGeneration)
        {
            _wikiSession = null; // 오류·시간 초과·멈춤·대화 바뀜: 세션을 잇지 않는다(다음 보내기는 새 세션)
            if (capture.Error is { } error && turn.Generation == chat.ConversationGeneration)
            {
                // 오류·시간 초과: 무엇이 왜 실패했는지 진단 카드로 알린다(사용자 요청 2026-12-11). 멈춤(취소)은 오류가 없어 카드를 남기지 않는다.
                // 시간 초과면 카드에 「시간 늘려 다시 보내기」 를 단다(사용자 제보 2026-12-11): 제한을 두 배로 저장하고 같은 질문·첨부를 새 세션으로 다시 보낸다.
                // 되물음에 답하던 차례면 새 세션에는 앞 질문이 없으므로 처음 질문까지 이은 글로 보낸다.
                Func<Task<bool>>? retry = null;
                if (error.Code == WikiTimeoutCode)
                {
                    var again = turn.AskedQuestion is null ? followUp : followUp with { Text = question };
                    var limit = (int)Math.Round(turn.Request.Timeout.TotalSeconds);
                    retry = () => chat.RetryWikiAfterTimeoutAsync(again, limit);
                }

                AddWikiDiagnosis(WikiDiagnosisFor(capture, null, error, turn, retry));
            }

            return;
        }

        // 가린 대화: SQL 블록의 자리표시를 나누기 전에 되돌린다(자리표시는 바인드처럼 읽힌다). 바인드 블록의 값은 질문에서 온 값이라 그대로 둔다.
        var restore = new WikiRestore();
        var result = WithFilledSources(WikiAnswer.Read(answer, turn.Vault is { } vault ? sql => RestoreWikiSql(sql, vault, restore) : null), capture, turn);
        _wikiSession = capture.SessionId is { Length: > 0 } session
            ? new WikiSession(turn.Wiki, session, turn.Generation, turn.Signature, result.Kind == WikiAnswerKind.Question ? question : null, turn.Vault)
            : null;
        var diagnosis = result.Kind is WikiAnswerKind.NoSql or WikiAnswerKind.Question ? WikiDiagnosisFor(capture, answer, null, turn) : null;
        var appToolsCalled = capture.Tools.Any(t => IsAppTool(t.Name)); // 앱 부탁을 앱 도구로 처리했다: SQL 이 없는 것이 맞는 답이다
        await ApplyWikiAnswerAsync(result, turn, question, ct, diagnosis, appToolsCalled).ConfigureAwait(true);
        if (result.Kind == WikiAnswerKind.NoSql && diagnosis is null && !appToolsCalled && turn.AskedQuestion is null && !followUp.IsFromSurface && !followUp.ForceApp
            && followUp.Images.Count == 0 && followUp.Files.Count == 0 && !string.IsNullOrWhiteSpace(followUp.Text))
        {
            chat.AddCard(AppResendCard(followUp, turn.Generation)); // SQL 없는 답: 앱에 대한 부탁이었다면 앱 명령으로 다시 보낸다(사용자 결정 2026-12-18)
        }

        chat.ProblemLog.FinishWiki(result.Kind.ToString()); // 문제 보고서 기록: 답 종류와 Oranda 가 한 일
        if (restore.Unknown.Count > 0)
        {
            chat.AddAssistantText(WikiChatText.F(WikiChatText.UnknownPlaceholders, string.Join(", ", restore.Unknown.Distinct(StringComparer.OrdinalIgnoreCase))));
        }
        else if (restore.Failed)
        {
            chat.AddAssistantText(WikiChatText.L(WikiChatText.RestoreFailed));
        }
    }

    /// <summary>답의 SQL 을 되돌린 결과: 사전에 없는 자리표시와 되돌리지 못했는지.</summary>
    private sealed class WikiRestore
    {
        public List<string> Unknown { get; } = [];

        public bool Failed { get; set; }
    }

    /// <summary>
    /// 위키가 출처 주석을 적지 않은 한 문장 SQL 에 이 차례에 Read 도구로 읽은 위키 파일로 출처 주석을 붙인다(사용자 결정 2026-12-18, <see cref="WikiSourceComment"/>).
    /// 위키가 적었거나(맨 앞 <c>/* 출처</c>) 읽은 위키 파일이 없거나 여러 문장이면 그대로. 경로는 위키 폴더 기준 상대 경로만 쓴다.
    /// </summary>
    private static WikiAnswerResult WithFilledSources(WikiAnswerResult result, WikiCapture capture, WikiTurn turn)
    {
        if (result is not { Kind: WikiAnswerKind.Query or WikiAnswerKind.Write, Sql: { } sql } || WikiSourceComment.HasSources(sql))
        {
            return result;
        }

        var read = capture.Tools
            .Where(t => t.Result is null or AiToolJudgement.Allowed or AiToolJudgement.Masked)
            .Select(t => WikiSourceComment.ReadPath(t.Name, t.Arguments))
            .OfType<string>();
        return WikiSourceComment.Build(read, turn.Wiki.Folder, turn.OtherWikis) is { } comment
            ? result with { Sql = WikiSourceComment.Prepend(sql, comment) }
            : result;
    }

    /// <summary>
    /// 이 이름이 앱 도구(orandactl)인가. 실행기는 일반 대화처럼 <c>mcp__orandactl__</c> 접두사를 뗀 이름을 넘기므로 앱 도구 목록(<see cref="AssistantTools"/>)과 견주고,
    /// 접두사가 붙은 채 온 이름도 앱 도구로 본다.
    /// </summary>
    private static bool IsAppTool(string name) =>
        AssistantTools.Find(name) is not null || name.StartsWith("mcp__orandactl__", StringComparison.Ordinal);

    /// <summary>
    /// 「앱 명령으로 다시 보내기」 카드(사용자 결정 2026-12-18): 누르면 같은 글을 앱 요청(<see cref="ChatFollowUp.ForceApp"/>)으로 다시 보낸다.
    /// 그사이 대화가 바뀌었으면 보내지 않고(null), 다른 답을 기다리는 중이면 기다리게 한다(false).
    /// </summary>
    private WikiAppResendCard AppResendCard(ChatFollowUp followUp, int generation) => new(() =>
    {
        if (generation != chat.ConversationGeneration)
        {
            return null;
        }

        if (IsRunning || _preparing || chat.IsBusy || chat.IsRunning)
        {
            return false;
        }

        chat.SubmitFollowUp(new ChatFollowUp(followUp.Text, []) { ForceApp = true });
        return true;
    });

    /// <summary>되돌리지 못한 자리표시를 잠시 바꿔 둘 바인드 이름의 머리(끝에 번호와 <c>_</c> 가 붙어 사전의 자리표시 모양이 아니다).</summary>
    private const string UnknownSentinel = ":oranda_unknown_";

    /// <summary>
    /// 답의 SQL 블록에서 이 대화의 사전이 만든 자리표시를 원래 값·주석으로 되돌린다(일반 대화·튜닝과 같은 <see cref="ISqlLiteralMasker.Restore"/>).
    /// 사전에 없는 자리표시(위키가 지어냈다)는 그대로 두고 모은다: 되돌림은 첫 모르는 자리표시에서 멈추므로
    /// 그 자리표시를 사전 모양이 아닌 이름으로 잠시 바꿔 다시 되돌리고, 끝나면 원래 글로 돌려놓는다. 되돌리다 실패하면 받은 글 그대로(가린 글이라 값이 새지 않는다).
    /// </summary>
    private string RestoreWikiSql(string sql, LiteralVault vault, WikiRestore outcome)
    {
        if (masker is null)
        {
            outcome.Failed = true;
            return sql;
        }

        var text = sql;
        var parked = new List<(string Sentinel, string Original)>();
        try
        {
            for (var i = 0; i < 200; i++)
            {
                var restored = masker.Restore(text, vault);
                if (restored.Succeeded)
                {
                    text = restored.Text;
                    foreach (var (sentinel, original) in parked)
                    {
                        text = text.Replace(sentinel, original, StringComparison.Ordinal);
                    }

                    return text;
                }

                var placeholder = restored.UnknownPlaceholder!;
                outcome.Unknown.Add(placeholder);
                var pattern = new System.Text.RegularExpressions.Regex(
                    @"(?<![A-Za-z0-9_$#])" + System.Text.RegularExpressions.Regex.Escape(placeholder) + @"(?![A-Za-z0-9_$#])",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
                var replaced = pattern.Replace(text, match =>
                {
                    var sentinel = UnknownSentinel + parked.Count.ToString(System.Globalization.CultureInfo.InvariantCulture) + "_";
                    parked.Add((sentinel, match.Value));
                    return sentinel;
                });
                if (string.Equals(replaced, text, StringComparison.Ordinal))
                {
                    break; // 바꿀 곳을 찾지 못했다: 같은 자리에서 다시 멈추지 않게 끝낸다
                }

                text = replaced;
            }
        }
#pragma warning disable CA1031 // 되돌림이 어떤 이유로 실패해도 받은 글(가린 글) 그대로 넣고 알리기만 한다.
        catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
        {
        }

        outcome.Failed = true;
        return sql;
    }

    /// <summary>차례 머리 한 줄: 「위키 「이름」 · ① /스킬 로 찾는 중…」.</summary>
    private static string WikiHeader(AiWikiEntry wiki) =>
        "위키 「" + wiki.Name + "」 · " + (wiki.Mode == WikiMode.Skill ? "① /" + (wiki.SkillName ?? string.Empty).Trim().TrimStart('/') : "② " + (wiki.IndexPath ?? "index.md")) + " 로 찾는 중…";

    /// <summary>
    /// 실행기의 사건을 대화 창에 넘기면서 세션 id 와 답 전체 글을 따로 받아 둔다. 세션 id 는 대화 창에 넘기지 않는다:
    /// 대화 창의 이어받기 id 는 일반 대화의 것이라, 위키 세션이 들어가면 칩을 끈 뒤 일반 대화가 위키 세션을 이어 받는다.
    /// </summary>
    /// <remarks>
    /// 시간 초과 오류(<c>wiki_timeout</c>)는 대화 창에 보일 글만 바꾼다(사용자 제보 2026-12-11: 「180초 어디에 설정된거야?」): 제한을 분으로 적고 늘리는 곳
    /// (위키 칩 ▾ > 시간 제한 · 설정 > AI > 위키 시간 제한)을 그대로 적는다. 진단·문제 보고서는 실행기가 낸 원래 오류를 쓴다(<see cref="WikiCapture.Error"/>).
    /// </remarks>
    private static async IAsyncEnumerable<AiEvent> Relay(IAsyncEnumerable<AiEvent> events, WikiCapture capture, TimeSpan timeout, [EnumeratorCancellation] CancellationToken ct = default)
    {
        await foreach (var e in events.WithCancellation(ct).ConfigureAwait(true))
        {
            switch (e)
            {
                case AiStarted started:
                    capture.SessionId = started.ResumeId ?? capture.SessionId;
                    yield return new AiStarted(null);
                    break;
                case AiTextDelta delta:
                    capture.Streamed.Append(delta.Text);
                    yield return e;
                    break;
                case AiFinal final:
                    capture.SessionId = final.ResumeId ?? capture.SessionId;
                    capture.Final = string.IsNullOrEmpty(final.Text) ? capture.Streamed.ToString() : final.Text;
                    yield return final with { ResumeId = null };
                    break;
                case AiToolCall call:
                    capture.Tools.Add(new WikiToolTrace(capture.Tools.Count + 1, call.ToolName, call.ArgumentsSummary ?? string.Empty, null, null, call.CallId));
                    yield return e;
                    break;
                case AiToolResult result:
                    var index = capture.Tools.FindLastIndex(t => t.Result is null && string.Equals(t.CallId, result.CallId, StringComparison.Ordinal));
                    if (index >= 0)
                    {
                        capture.Tools[index] = capture.Tools[index] with { Result = result.Judgement, Output = result.Output };
                    }
                    else
                    {
                        capture.Tools.Add(new WikiToolTrace(capture.Tools.Count + 1, result.ToolName, string.Empty, result.Judgement, result.Output, result.CallId));
                    }

                    yield return e;
                    break;
                case AiError { Code: WikiTimeoutCode } timedOut:
                    capture.Error = timedOut;
                    yield return timedOut with { Message = WikiText.F(WikiText.TimeoutStopped, WikiText.Timeout((int)Math.Round(timeout.TotalSeconds))) };
                    break;
                case AiError error:
                    capture.Error = error;
                    yield return e;
                    break;
                default:
                    yield return e;
                    break;
            }
        }
    }

    /// <summary>
    /// 답을 반영한다(사용자 결정 2026-12-11): SQL 이 있으면 대화가 쓴 접속으로 새 SQL 탭을 열어 바로 넣는다(차이 미리보기·확인 없음).
    /// 조회 한 문장이고 질문이 실행을 바랐으면 그 탭에서 실행하고, 그 밖의 조회는 「실행」 카드를 남긴다. 쓰기·여러 문장은 열기만 한다(실행하지 않는다).
    /// </summary>
    /// <param name="diagnosis">SQL 없이 끝난 차례(NoSql·Question)에서 찾은 실행 문제 카드. 있으면 NoSql 의 「SQL 블록이 없어」 안내 대신, Question 이면 되물음 안내 뒤에 남긴다.</param>
    /// <param name="appToolsCalled">이 차례에 앱 도구를 불렀다(설계 2026-12-18 wiki-app-tools §B). NoSql 이어도 「SQL 블록이 없어」 안내를 붙이지 않는다.</param>
    private async Task ApplyWikiAnswerAsync(WikiAnswerResult result, WikiTurn turn, string question, CancellationToken ct, WikiDiagnosisCard? diagnosis = null, bool appToolsCalled = false)
    {
        switch (result.Kind)
        {
            case WikiAnswerKind.Query or WikiAnswerKind.Write when SameAsLastTab(result, turn) is { } same:
                // 직전 위키 탭과 같은 SQL: 새 탭을 열지 않고 그 탭의 바인드만 바꾼다(설계 결정 13).
                if (result.Binds.Count == 0)
                {
                    chat.AddAssistantText(WikiChatText.F(WikiChatText.LastTabSameSql, same.Title));
                }
                else
                {
                    await ApplyWikiBindsToLastTabAsync(result.Binds, turn, question, ct).ConfigureAwait(true);
                }

                break;
            case WikiAnswerKind.Query:
            case WikiAnswerKind.Write:
            case WikiAnswerKind.MultipleStatements:
                await OpenWikiSqlAsync(result, turn, question, ct).ConfigureAwait(true);
                break;
            case WikiAnswerKind.BindsOnly:
                await ApplyWikiBindsToLastTabAsync(result.Binds, turn, question, ct).ConfigureAwait(true);
                break;
            case WikiAnswerKind.Question:
                chat.AddAssistantText(WikiQuestionText);
                AddWikiDiagnosis(diagnosis);
                break;
            default:
                if (diagnosis is null && !appToolsCalled)
                {
                    chat.AddAssistantText(WikiNoSqlText);
                }
                else
                {
                    AddWikiDiagnosis(diagnosis);
                }

                break;
        }
    }

    /// <summary>
    /// 이 차례의 도구 발췌·답·오류에서 실행 문제를 찾아 진단 카드를 만든다(<see cref="WikiRunDiagnosis"/>). 찾은 문제가 없으면 null.
    /// 카드의 화면 글은 이 차례의 사전으로 자리표시를 되돌려 보인다(가리는 대화, 화면 전용).
    /// </summary>
    private WikiDiagnosisCard? WikiDiagnosisFor(WikiCapture capture, string? answer, AiError? error, WikiTurn turn, Func<Task<bool>>? retry = null)
    {
        var problems = WikiRunDiagnosis.Diagnose(capture.Tools, answer, error);
        return problems.Count == 0 ? null : new WikiDiagnosisCard(problems, turn.Vault, chat.RequestProblemReport, retry);
    }

    /// <summary>위키 실행기의 시간 초과 오류 코드.</summary>
    private const string WikiTimeoutCode = "wiki_timeout";

    /// <summary>진단 카드를 대화 창에 남기고 문제 보고서 기록(이 차례의 진단 줄)에도 적는다.</summary>
    private void AddWikiDiagnosis(WikiDiagnosisCard? card)
    {
        if (card is null)
        {
            return;
        }

        chat.AddCard(card);
        chat.ProblemLog.AddDiagnosis(card.ReportLines);
    }

    /// <summary>
    /// 답의 SQL 이 직전 위키 탭의 지금 글과 같은 문장이면 그 탭. 아니면(탭이 없거나 닫힘) null.
    /// 맨 앞 출처 주석·공백·끝 표지 차이는 보지 않는다(위키가 같은 SQL 에 출처 주석만 달리 써 보내도 새 탭을 열지 않게).
    /// </summary>
    private WikiLastTab? SameAsLastTab(WikiAnswerResult result, WikiTurn turn) =>
        turn.LastTab is { } last && result.Sql is { } sql && wikiTabs?.Snapshot(last.TabId) is { } snapshot
        && string.Equals(SqlShape(sql), SqlShape(snapshot.Text), StringComparison.Ordinal) ? last : null;

    /// <summary>
    /// 견줄 모양: 한 문장이면 그 문장 글(문장 나누기가 앞 주석·끝 <c>;</c>·<c>/</c> 를 뗀다, 힌트 주석은 남는다), 아니면 글 전체. 공백은 하나로.
    /// </summary>
    private static string SqlShape(string sql)
    {
        var statements = StatementSplitter.Split(sql, SplitOptions.Default).Where(s => !string.IsNullOrWhiteSpace(s.Text)).ToList();
        var text = statements.Count == 1 ? statements[0].Text : sql;
        return string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).TrimEnd(' ', ';', '/');
    }

    /// <summary>
    /// 바인드 값만 온 답(또는 같은 SQL)을 직전 위키 탭의 「바인드 변수」 목록에 넣는다(설계 결정 13). 새 탭은 열지 않는다.
    /// 그 탭이 조회 한 문장이고 질문이 실행을 바랐고 접속이 있으면 그 탭을 실행한다(새 탭 실행과 같은 길). 탭이 없거나 닫혔으면 그렇다고 알리고 값만 보인다.
    /// </summary>
    private async Task ApplyWikiBindsToLastTabAsync(IReadOnlyDictionary<string, string> binds, WikiTurn turn, string question, CancellationToken ct)
    {
        var given = string.Join(", ", binds.Select(b => b.Key + "=" + b.Value));
        if (turn.LastTab is not { } last || wikiTabs is not { } tabs)
        {
            chat.AddAssistantText(WikiChatText.F(WikiChatText.NoLastTab, given));
            return;
        }

        if (tabs.SetBinds(last.TabId, binds) is not { } applied)
        {
            chat.AddAssistantText(WikiChatText.F(WikiChatText.LastTabClosed, last.Title, given));
            return;
        }

        if (applied.Count == 0)
        {
            chat.AddAssistantText(WikiChatText.F(WikiChatText.LastTabNoMatchingBinds, last.Title, given));
            return;
        }

        chat.AddAssistantText(WikiChatText.F(WikiChatText.LastTabBindsChanged, last.Title, string.Join(", ", applied.Select(b => b.Key + "=" + b.Value))));
        if (tabs.Snapshot(last.TabId) is not { } snapshot || !IsSingleQuery(snapshot.Text))
        {
            return; // 쓰기·여러 문장은 실행하지 않는다
        }

        if (!WikiRunIntent.AsksToRun(question) || turn.ConnectionId is null || !turn.Connected)
        {
            chat.AddCard(RunCard(tabs, last.TabId, last.Title));
            return;
        }

        var ran = await tabs.RunAsync(last.TabId, ct).ConfigureAwait(true);
        chat.AddAssistantText(WikiChatText.F(ran ? WikiChatText.LastTabRan : WikiChatText.LastTabRunStopped, last.Title));
        if (!ran)
        {
            chat.AddCard(RunCard(tabs, last.TabId, last.Title));
        }
    }

    /// <summary>글이 조회 한 문장인가(위키 흐름이 스스로 실행해도 되는 것).</summary>
    private static bool IsSingleQuery(string text) =>
        StatementSplitter.Split(text, SplitOptions.Default).Where(s => !string.IsNullOrWhiteSpace(s.Text)).ToList() is [{ Kind: StatementKind.Query }];

    /// <summary>
    /// 새 SQL 탭(활성)에 답의 SQL 을 넣고 바인드 값을 그 탭의 「바인드 변수」 목록에 넣는다(SQL 의 바인드 변수는 그대로 둔다).
    /// 값은 답이 준 것, 없으면 원래 탭(프롬프트에 SQL 을 실은 편집기 탭 → 직전 위키 탭)의 지금 값을 이어받는다(설계 결정 15, <see cref="WikiTabBinds"/>).
    /// 실행은 조회 한 문장·실행을 바란 질문·접속이 있을 때만, 사용자가 「문장 실행」 을 누른 것과 같은 길로 한다(바인드 확인·운영 안전장치를 건너뛰지 않는다).
    /// </summary>
    private async Task OpenWikiSqlAsync(WikiAnswerResult result, WikiTurn turn, string question, CancellationToken ct)
    {
        var title = WikiTabTitle(question);
        var (binds, carried) = WikiTabBinds(result, turn);
        if (wikiTabs is not { } tabs || tabs.Open(title, result.Sql!, turn.ConnectionId, binds, question) is not { } tabId)
        {
            chat.AddAssistantText(WikiNoTabText);
            return;
        }

        _wikiLastTab = new WikiLastTab(tabId, title, turn.Generation, turn.Signature);
        if (turn.BasedOn is { } basedOn)
        {
            chat.AddAssistantText(WikiChatText.F(WikiChatText.BasedOn, basedOn)); // 프롬프트에 실은 편집기 탭은 덮어쓰지 않았다
        }

        if (result.Kind != WikiAnswerKind.Query)
        {
            chat.AddAssistantText(result.Kind switch
            {
                WikiAnswerKind.Write when result.StatementKind is StatementKind.Ddl or StatementKind.PlSql => WikiDdlOpenedText,
                WikiAnswerKind.Write => WikiWriteOpenedText,
                _ => WikiMultipleOpenedText,
            });
            AddWikiBindNotes(result, binds, carried);
            return;
        }

        var asks = WikiRunIntent.AsksToRun(question);
        if (!asks || turn.ConnectionId is null || !turn.Connected)
        {
            // 접속 없는 탭·접속하지 않은 접속의 탭은 스스로 실행하지 않는다(접속 고르기·비밀번호 창이 저절로 뜨지 않게)
            chat.AddAssistantText(!asks ? WikiOpenedText : turn.ConnectionId is null ? WikiNoConnectionText : WikiNotConnectedText);
            AddWikiBindNotes(result, binds, carried);
            chat.AddCard(RunCard(tabs, tabId, title));
            return;
        }

        var ran = await tabs.RunAsync(tabId, ct).ConfigureAwait(true);
        chat.AddAssistantText(ran ? WikiRanText : WikiRunStoppedText);
        AddWikiBindNotes(result, binds, carried);
        chat.AddCard(RunCard(tabs, tabId, title)); // 멈췄으면 값을 넣거나 접속한 뒤 한 번에 다시 실행하게, 실행했어도 다시 실행·위키 등록(2c 작업 6)
    }

    /// <summary>
    /// 「실행」 카드: 누를 때 탭이 아직 있으면 실행한다(닫혔으면 null). 「위키에 등록」 은 그 탭을 활성으로 만들어 등록을 연다.
    /// 탭이 닫히면(이미 닫혔으면 바로) 「위키에 등록」 을 끈다.
    /// </summary>
    internal static WikiSqlRunCard RunCard(IWikiSqlTabs tabs, Guid tabId, string title)
    {
        var card = new WikiSqlRunCard(
            title,
            async token => await tabs.RunAsync(tabId, token).ConfigureAwait(true) ? true : tabs.IsOpen(tabId) ? false : null,
            token => tabs.RegisterAsync(tabId, token));
        if (!tabs.IsOpen(tabId))
        {
            card.MarkTabClosed();
            return card;
        }

        EventHandler<Guid>? closed = null;
        closed = (_, id) =>
        {
            if (id == tabId)
            {
                tabs.TabClosed -= closed;
                card.MarkTabClosed();
            }
        };
        tabs.TabClosed += closed;
        return card;
    }

    /// <summary>
    /// 새 탭에 넣을 바인드 값(설계 결정 15, 사용자 제보 2026-12-11: 컬럼 별칭만 고친 SQL 이 빈 바인드로 열렸다).
    /// 새 SQL 에 나오는 이름마다(대소문자 무시, 앞 <c>:</c> 뗌) 답의 바인드 블록 값 → 프롬프트에 SQL 을 실은 편집기 탭(보낼 때 잡아 둔 탭)의 지금 값
    /// → 직전 위키 탭의 지금 값 차례로 고른다. 닫힌 탭·다른 접속에 묶인 탭은 건너뛴다. 바인드 값은 이 PC 안에서만 옮기므로(위키로 보내지 않는다) 가리는 대화에서도 그대로 옮긴다.
    /// 넣을 값 전체와 원래 탭마다 이어받은 값을 돌려준다.
    /// </summary>
    private (IReadOnlyDictionary<string, string> Binds, IReadOnlyList<WikiCarriedBinds> Carried) WikiTabBinds(WikiAnswerResult result, WikiTurn turn)
    {
        var binds = new Dictionary<string, string>(result.Binds, StringComparer.OrdinalIgnoreCase);
        var carried = new List<WikiCarriedBinds>();
        if (wikiTabs is not { } tabs || result.BindNames.Count == 0)
        {
            return (binds, carried);
        }

        var sources = new List<Guid>();
        if (turn.SourceTabId is { } source)
        {
            sources.Add(source);
        }

        if (turn.LastTab is { } last && !sources.Contains(last.TabId))
        {
            sources.Add(last.TabId);
        }

        foreach (var id in sources)
        {
            if (tabs.Snapshot(id) is not { } snapshot || (snapshot.ConnectionProfileId is { } connection && connection != turn.ConnectionId))
            {
                continue; // 닫혔거나 다른 접속으로 바뀐 탭
            }

            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (name, value) in snapshot.Binds)
            {
                values[name.TrimStart(':')] = value;
            }

            var taken = new List<KeyValuePair<string, string>>();
            foreach (var name in result.BindNames.Select(n => n.TrimStart(':')))
            {
                if (!binds.ContainsKey(name) && values.TryGetValue(name, out var value))
                {
                    binds[name] = value;
                    taken.Add(new KeyValuePair<string, string>(name, value));
                }
            }

            if (taken.Count > 0)
            {
                carried.Add(new WikiCarriedBinds(snapshot.Title, taken));
            }
        }

        return (binds, carried);
    }

    /// <summary>
    /// 답이 준 바인드 값, 원래 탭에서 이어받은 값(탭마다 한 줄), 그래도 값이 없는 바인드 이름을 한 줄씩 남긴다(없으면 남기지 않는다).
    /// </summary>
    private void AddWikiBindNotes(WikiAnswerResult result, IReadOnlyDictionary<string, string> binds, IReadOnlyList<WikiCarriedBinds> carried)
    {
        if (result.Binds.Count > 0)
        {
            var used = result.BindNames.Where(result.Binds.ContainsKey).Select(n => n + "=" + result.Binds[n]);
            chat.AddAssistantText(WikiChatText.F(WikiChatText.BindsUsed, string.Join(", ", used)));
        }

        foreach (var from in carried)
        {
            var pairs = string.Join(", ", from.Binds.Select(b => b.Key + "=" + (b.Value.Length == 0 ? "NULL" : b.Value)));
            chat.AddAssistantText(WikiChatText.F(WikiBindsCarriedText, pairs, from.Title));
        }

        var missing = result.BindNames.Select(n => n.TrimStart(':')).Where(n => !binds.ContainsKey(n)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (missing.Count > 0)
        {
            chat.AddAssistantText(WikiChatText.F(WikiChatText.BindsMissing, string.Join(", ", missing)));
        }
    }

    /// <summary>새 탭 제목: 질문의 첫 줄(공백을 하나로)을 <see cref="WikiTabTitleLength"/> 자까지. 비면 「SQL」.</summary>
    internal static string WikiTabTitle(string question)
    {
        var line = (question ?? string.Empty).Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) ?? string.Empty;
        line = string.Join(' ', line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return line.Length == 0 ? "SQL" : line.Length <= WikiTabTitleLength ? line : line[..WikiTabTitleLength].TrimEnd() + "…";
    }
}
