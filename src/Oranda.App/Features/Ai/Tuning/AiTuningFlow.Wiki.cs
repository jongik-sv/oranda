using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Oranda.App.Features.Ai.Chat;
using Oranda.App.Features.Ai.Wiki;
using Oranda.Core.Ai.Contracts;
using Oranda.Core.Ai.Gate;
using Oranda.Core.Ai.Profiles;
using Oranda.Core.Ai.Wiki;
using Oranda.Core.Extensibility;
using Oranda.Language.Ai.Wiki;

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
}
