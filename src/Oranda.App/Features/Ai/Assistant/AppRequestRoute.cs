using System.Text.RegularExpressions;

namespace Oranda.App.Features.Ai.Assistant;

/// <summary>
/// 위키를 켠 대화에서 이 글이 앱에 대한 부탁인지 가른다(설계 2026-12-16 ai-menu-help §3.5). 앱 요청 = 앱의 물건(메뉴 명령·도구 창·설정의 이름)과
/// 그 물건에 할 수 있는 일(「락 모니터 열어줘」「글자 좀 키워줘」), 또는 그 물건을 쓰는 법을 묻는 말(「실행 계획은 어떻게 봐?」).
/// <para>
/// 묻는 말도 하는 일이 그 물건에 맞아야 한다: 「실행 계획 어떻게 <u>고쳐</u>?」「락 어떻게 <u>풀어</u>?」 는 SQL 질문이다. 하는 일이 없으면(「이력 창 어디 있어?」)
/// 창·설정의 이름이거나 화면·앱을 함께 말했을 때만 참이다. 그중 「어떻게」 로 물으면 창 이름만으로는 안 된다: 「실행 계획 어떻게 <u>돼</u>?」「컴파일 오류 어떻게 <u>해</u>?」 는
/// SQL 질문이고, 창이 아닌 설정을 「하다」 로 물은 것(「다크 모드 어떻게 해요?」)만 앱 질문이다. 제목에서 일을 떼고 남은 조각(「정렬 해제」 의 정렬)은 그 일과 함께일 때만 앱 물건이다.
/// </para>
/// <para>
/// SQL 질문을 빼앗는 쪽이 더 나쁘므로 애매하면 거짓이다. 그래서 글 전체를 낱말로 나눠 <b>모든 낱말</b>이 앱 물건·하는 일·묻는 말·군말 중 하나일 때만 참이 될 수 있다.
/// 모르는 낱말이 하나라도 있으면(「<u>주문</u> 목록 보여줘」「업데이트 <u>일시가</u> 오늘인 행」) 거짓이다.
/// 데이터 이야기에도 쓰는 이름(「바인드 값」「조회 결과」「언어」)은 창·메뉴를 함께 말했거나 「열어·켜」 처럼 앱에만 하는 일일 때만 앱 물건으로 본다.
/// 「언어」 는 그 설정에만 있는 값과 바꾸는 일을 함께 말해도 된다(「언어를 영어로 바꿔줘」).
/// </para>
/// 만든 뒤에는 읽기만 하므로 스레드에 안전하다. 이름은 한국어만 안다(영어로만 쓴 글은 거짓).
/// </summary>
public sealed partial class AppRequestRoute
{
    /// <summary>이보다 긴 글은 설명이 붙은 질문으로 본다.</summary>
    private const int MaxLength = 80;

    private const string Open = "열", Close = "닫", TurnOn = "켜", TurnOff = "끄", Show = "보", Hide = "숨기", Change = "바꾸", Set = "설정",
        Grow = "키우", Shrink = "줄이", Raise = "늘리", Reset = "초기화", Make = "만들", Do = "하", Use = "쓰", Run = "실행";

    /// <summary>하는 일: 줄기 | 부탁하는 꼴(뒤에 「줘·주세요」 가 붙는다) | 그대로 쓰는 꼴.</summary>
    private static readonly string[] VerbForms =
    [
        "열|열어,띄워|열기,여는,열려면,열고,열면,띄우기,띄우는,띄우려면,띄우고",
        "닫|닫아|닫기,닫는,닫으려면,닫고,닫은",
        "켜|켜|켜기,켜는,켜려면,켜고",
        "끄|꺼|끄기,끄는,끄려면,끄고",
        "보|봐,보여|보기,보는,보려면,보고,보이기,보이게,볼래",
        "숨기|숨겨,감춰|숨기기,숨기는,숨기려면,숨긴,숨김,감추기,감추는",
        "바꾸|바꿔|바꾸기,바꾸는,바꾸려면,바꾸고,바꿀",
        "키우|키워,크게|키우기,키우는,키우려면,키우고",
        "줄이|줄여,작게|줄이기,줄이는,줄이려면,줄이고",
        "늘리|늘려,높여,올려|늘리기,늘리는,늘리려면,늘리고,높이기,높이는,올리기,올리는",
        "줄이|낮춰,내려|낮추기,낮추는,내리기,내리는",
        "초기화|원래대로,돌려,되돌려|되돌리기,되돌리는,되돌리려면,되돌리고,돌리는",
        "내보내|내보내|내보내기,내보내는,내보내려면,내보내고",
        "가져오|가져와|가져오기,가져오는,가져올,가져오려면,가져오고",
        "만들|만들어|만들기,만드는,만들려면,만들고,만들던",
        "지우|지워|지우기,지우는,지우려면",
        "끊|끊어|끊기,끊는,끊으려면",
        "고르|골라|고르기,고르는",
        "찾|찾아|찾기,찾는",
        "붙이|붙여|붙이기,붙이는,붙여넣기",
        "넣|넣어|넣기,넣는",
        "비우|비워|비우기,비우는",
        "나누|나눠|나누기,나누는",
        "고치|고쳐|고치기,고치는",
        "접|접어|접기,접는",
        "펼치|펼쳐|펼치기,펼치는,펼친",
        "거르|걸러|거르기,거르는",
        "빼|빼|빼기,빼는",
        "받|받아|받기,받는",
        "달|달아|달기,다는",
        "풀|풀어|풀기,푸는",
        "세|세어|세기,세는",
        "쓰|써|쓰기,쓰는,쓰려면",
        "끝내|끝내|끝내기,끝내는",
    ];

    /// <summary>「~하다」 로 쓰는 일: 낱말 → 줄기. 낱말만 써도 일이다(「업데이트 확인」).</summary>
    private static readonly Dictionary<string, string> DoVerbs = new(StringComparer.Ordinal)
    {
        ["변경"] = Change, ["확대"] = Grow, ["축소"] = Shrink, ["복원"] = Reset, ["초기화"] = Reset, ["삭제"] = "지우", ["종료"] = "끝내",
        ["저장"] = "저장", ["확인"] = "확인", ["실행"] = Run, ["오픈"] = Open, ["취소"] = "취소", ["중지"] = "중지", ["복사"] = "복사", ["추가"] = "추가", ["수집"] = "수집",
        ["검색"] = "검색", ["전환"] = "전환", ["적용"] = "적용", ["고정"] = "고정", ["이동"] = "이동", ["분할"] = "분할", ["정렬"] = "정렬", ["포맷"] = "포맷",
        ["편집"] = "편집", ["등록"] = "등록", ["해제"] = "해제", ["설치"] = "설치", ["비교"] = "비교", ["해설"] = "해설", ["설명"] = "설명", ["튜닝"] = "튜닝",
        ["사용"] = Use, ["컴파일"] = "컴파일", ["추출"] = "추출", ["토글"] = "토글", ["삽입"] = "삽입", ["지정"] = "지정", ["복제"] = "복제", ["새로고침"] = "새로고침",
    };

    /// <summary>데이터·SQL 이야기에도 흔히 쓰는 낱말. 이것뿐인 이름은 그 자체로 앱 물건이 아니다.</summary>
    private static readonly HashSet<string> DataWords = Split(
        "행 열 값 컬럼 테이블 쿼리 sql 문장 문 문서 결과 조회 데이터 이력 세션 바인드 변수 오류 기간 개수 일수 건수 메시지 객체 스크립트 통계 인덱스 후보 계획 목록 이름 "
        + "순서 선택 영역 커서 코드 정보 명세 본문 파일 전체 모두 모든 새 다음 이전 이 그 현재 실제 같은 다시 참조 정의 크기 페이지 최대 보관 수 단어 글 줄 주석 조각 출력 상세 "
        + "편집기 대상 하위 끝 빈 null 인 select ddl dml insert csv xml id 오름차순 내림차순 프로시저 함수 소스 구조 추천 템플릿");

    /// <summary>앱 화면의 일부를 부르는 낱말. 이름 바로 뒤에 오면 그 이름은 앱 물건이다(「이력 창」).</summary>
    private static readonly HashSet<string> ScreenWords = Split("창 화면 패널 메뉴 탭 도구창 대화상자");

    private static readonly string[] ScreenSuffixes = ["설정", "창", "화면"];

    /// <summary>앱 안이라고 밝히는 낱말(「메뉴에서 …」「Oranda 에서 …」). 「메뉴」 만으로는 메뉴 테이블 이야기일 수 있다.</summary>
    private static readonly HashSet<string> PlaceWords = Split("메뉴에서 메뉴에 앱 앱에서 앱에 oranda 오란다 오란다에서");

    /// <summary>그 자체가 하는 일인 제목. 창이 아니므로 이름만으로는 앱 물건을 묻는 말이 아니다(「커밋 방법 알려줘」).</summary>
    private static readonly HashSet<string> WorkTitles = Split("커밋 롤백 반영 잘라내기 들여쓰기 내어쓰기");

    private static readonly HashSet<string> AskWords = Split("어떻게 어디 어디서 어디에 어디에서 방법 법");

    /// <summary>묻는 말과 함께일 때만 군말인 낱말.</summary>
    private static readonly HashSet<string> AskFillers = Split("있어 있어요 있지 있지요 있나 있나요 있니 있습니까 있을까 있을까요 알려 알려줘 알려줘요 알려줄래 가르쳐줘 궁금해 궁금해요 뭐야 뭐지 돼 돼요 되나 되나요 됩니까");

    /// <summary>묻는 말과 함께일 때만 군말인 「하다」(「어떻게 하나요?」). 「되다」 와 달리 할 일을 묻는다.</summary>
    private static readonly HashSet<string> AskDoFillers = Split("하나요 하지 하나 합니까 해요 해야 하는지 하면");

    /// <summary>「~해줘」 만 떨어져 나온 꼴(「초기화 해줘」「크게 해줘」).</summary>
    private static readonly HashSet<string> DoWords = Split("해 해줘 해줘요 해줄래 해줄래요 하고 할래");

    private static readonly HashSet<string> Fillers = Split(
        "좀 지금 바로 이제 한번 제발 혹시 근데 그럼 그냥 줘 줘요 있는지 싶어 싶어요 싶은데 싶습니다 더 조금 많이 살짝 다시 마이바티스 그리드 편집기 내 은 는 이 가 을 를 도 의 에 에서 에서는 기능");

    /// <summary>제목·설정 이름에 없지만 흔히 쓰는 말. <c>w</c> 여닫는 것, <c>s</c> 값을 바꾸는 것, <c>z</c> 크기만 바꾸는 것, <c>l</c> 화면 배치, <c>m</c> 만드는 것, <c>v</c> 그 말이 곧 새 값인 것(「어둡게 해줘」), <c>c</c> 새것이 있는지 확인하는 것, <c>d</c> 데이터 이야기에도 흔한 앱 이름.</summary>
    private static readonly (string Name, string Kind)[] CommonNames =
    [
        ("도움말", "w"), ("매뉴얼", "w"), ("환경설정", "w"), ("환경 설정", "w"), ("설정", "w"), ("이력", "w"), ("출력", "w"), ("메시지", "w"), ("바인드 변수", "w"), ("단축키", "ws"), ("단축키 목록", "w"),
        ("테마", "s"), ("글꼴", "s"), ("다크 모드", "s"), ("라이트 모드", "s"), ("어두운 모드", "s"), ("밝은 모드", "s"), ("다크 테마", "s"), ("라이트 테마", "s"),
        ("글자", "z"), ("화면", "z"), ("화면 전체", "z"), ("레이아웃", "l"), ("창 배치", "l"), ("테이블 정의서", "m"), ("AI 챗", "w"), ("AI 채팅", "w"),
        ("옵션 창", "w"), ("접속 창", "w"), ("새 접속", "m"), ("새 버전", "c"), ("어둡게", "v"), ("밝게", "v"), ("영어 화면", "v"), ("한국어 화면", "v"), ("한글 화면", "v"),
        ("언어", "d"), ("이력 기록", "d"), ("사용자 문서", "d"), ("변경 일지", "d"), ("화면 언어", "s"), ("앱 언어", "s"),
    ];

    /// <summary>「언어」 설정에만 있는 값. 데이터에 쓰는 코드(EN·KO)와 글자 이야기일 수 있는 말(한글·영문)은 넣지 않는다.</summary>
    private static readonly HashSet<string> LanguageValues = Split("영어 한국어 english korean");

    private readonly Dictionary<string, AppName> _names = new(StringComparer.Ordinal);
    private readonly HashSet<string> _values = new(StringComparer.Ordinal);
    private readonly int _longestName;

    /// <param name="titles">메뉴 명령과 도구 창의 한국어 제목(화면에 보이는 그대로, 「…」·「(…)」·「켜기/끄기」 가 붙어 있어도 된다).</param>
    /// <param name="settings">설정의 이름과 흔히 쓰는 말(한국어).</param>
    /// <param name="values">고르는 설정의 값을 부르는 말(「어둡게」「영어」).</param>
    public AppRequestRoute(IReadOnlyList<string> titles, IReadOnlyList<string> settings, IReadOnlyList<string> values)
    {
        ArgumentNullException.ThrowIfNull(titles);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(values);

        foreach (var title in titles)
        {
            AddTitle(title);
        }

        foreach (var setting in settings)
        {
            AddSetting(setting);
        }

        foreach (var (name, kind) in CommonNames)
        {
            var entry = Entry(Tokens(name)!);
            entry.Window |= kind.Contains('w', StringComparison.Ordinal);
            entry.Setting |= kind.Contains('s', StringComparison.Ordinal) || kind == "v";
            entry.Size |= kind == "z";
            entry.IsValue |= kind == "v";
            entry.DataOnly |= kind == "d";
            if (kind == "l")
            {
                entry.Own.UnionWith([Reset, "저장", "적용", "지우"]);
            }
            else if (kind == "m")
            {
                entry.Own.Add(Make);
            }
            else if (kind == "c")
            {
                entry.Own.Add("확인");
            }
        }

        Entry(["언어"]).OwnValues.UnionWith(LanguageValues);

        foreach (var value in values)
        {
            if (Tokens(value) is [var word])
            {
                _values.Add(word);
            }
        }

        _longestName = _names.Count == 0 ? 0 : _names.Values.Max(n => n.Words);
    }

    /// <summary>앱에 대한 부탁이나 앱 쓰는 법을 묻는 말이면 참. 애매하면 거짓.</summary>
    public bool IsAppRequest(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var trimmed = text.Trim();
        if (trimmed.Length is 0 or > MaxLength || Tokens(trimmed) is not { Count: > 0 } words || (Read(words) ?? ReadUnglued(words)) is not { } sentence)
        {
            return false;
        }

        var things = sentence.Things.Where(sentence.IsAppThing).ToList();

        // 앱 물건으로 못 본 이름과, 어느 일과도 맞지 않아 다른 이름을 꾸미기만 하는 이름(「접속 실행 이력 보여줘」)은 데이터 낱말이다.
        var hasData = sentence.HasDataWord || things.Count < sentence.Things.Count
            || (sentence.Verbs.Count > 0 && things.Count > 1 && things.Any(t => !t.OnScreen && !t.Inside && !t.NamesSettings && !sentence.Verbs.Any(v => Fits(v, t, sentence))));
        if (things.Count == 0 || (sentence.HasValue && !things.Any(t => t.Name.TakesValue)))
        {
            return false;
        }

        if (sentence.Asks)
        {
            if (sentence.Verbs.Count == 0)
            {
                return !hasData && (sentence.InApp || things.Any(t => t.OnScreen || (sentence.How
                    ? (sentence.AsksToDo && t.Name is { Setting: true, Window: false }) // 「다크 모드 어떻게 해요?」. 「실행 계획 어떻게 돼?」 는 SQL 질문이다
                        || t.Name.NamesScreen // 「환경설정은 어떻게 하나요?」「단축키 설정 어떻게 해?」「바인드 변수 창 어떻게 해?」
                    : t.Name.Window || t.Name.Setting))); // 「이력 창 어디 있어?」
            }

            // 「결과를 엑셀로 내보내는 방법」: 데이터 낱말이 섞여도 그 일이 앱 물건의 일이면 쓰는 법을 묻는 말이다.
            return (!hasData || sentence.Verbs.Any(v => things.Any(t => t.Name.Own.Contains(v))))
                && sentence.Verbs.All(v => things.Any(t => Fits(v, t, sentence) || (v == Use && (t.Name.Window || t.Name.Setting)))); // 「AI 챗은 어떻게 써?」
        }

        if (sentence.Verbs.Count == 0)
        {
            return !hasData && things[^1] is { OnScreen: true, Name.Window: true }; // 「폰트 설정창」: 창이라고까지 말했으면 여는 일을 줄인 말이다
        }

        return !hasData && sentence.Verbs.All(v => things.Any(t => Fits(v, t, sentence)));
    }

    /// <summary>이 일이 이 물건에 할 수 있는 일인가.</summary>
    private static bool Fits(string verb, Thing thing, Sentence sentence)
    {
        var name = thing.Name;
        if (name.Own.Contains(verb))
        {
            return true;
        }

        return verb switch
        {
            // 「설정 보여줘」「설정 실행해줘」 는 설정 값·설정 테이블 이야기일 수 있다: 창이나 무엇의 설정인지(「글꼴 설정 보여줘」)를 함께 말해야 한다.
            Show or Run when name.Key == "설정" => thing.OnScreen || thing.OfSetting,
            Run => name.Window && (thing.OnScreen || !name.EndsWithData), // 「락 모니터 실행해줘」: 창을 여는 말이다. 「매퍼 쿼리 실행해줘」 는 SQL 을 돌리라는 말일 수 있다
            Open or Close or Show or Hide => name.Window || sentence.Verbs.Any(name.Own.Contains), // 「객체 검색 열어줘」: 일 이름이 곧 창 이름이다
            TurnOn or TurnOff => name.Window || name.Setting || name.Automatic.Count > 0, // 「업데이트 확인 꺼줘」
            Change => name.Setting || (name.Window && thing.Toward) || (sentence.HasValue && name.TakesValue), // 「어두운 테마로 바꿔줘」
            Set or Reset => name.Setting,
            Grow or Shrink => name.Setting || name.Size,
            Raise => name.Setting, // 「글자 10으로 늘려줘」 는 열 길이 이야기일 수 있다
            Do => name.TakesValue && (sentence.HasValue || thing.Toward), // 「글자 크기 14로 해줘」「고대비로 해줘」
            _ => name.Automatic.Contains(verb) && sentence.Verbs.Any(v => v is TurnOn or TurnOff), // 「자동 저장 꺼줘」
        };
    }

    // ---- 글 읽기 ----

    /// <summary>창을 부르는 낱말을 이름에 붙여 쓴 글(「설정<u>창</u> 열어줘」「락 모니터<u>창</u>」)을 띄어 쓴 것처럼 다시 읽는다. 붙은 것이 없으면 null.</summary>
    private Sentence? ReadUnglued(List<string> words)
    {
        var split = new List<string>(words.Count + 1);
        foreach (var word in words)
        {
            var bare = Bare(word);
            if (ScreenWords.Where(s => bare.Length > s.Length && bare.EndsWith(s, StringComparison.Ordinal)).MaxBy(s => s.Length) is { } screen)
            {
                split.Add(bare[..^screen.Length]);
                split.Add(screen + word[bare.Length..]);
            }
            else
            {
                split.Add(word);
            }
        }

        return split.Count > words.Count ? Read(split) : null;
    }

    /// <summary>낱말을 앞에서부터 가른다. 모르는 낱말이 있으면 null.</summary>
    private Sentence? Read(List<string> words)
    {
        var sentence = new Sentence();
        var askOnly = false;
        var nameEnd = -1;
        var valueEnd = -1;
        for (var i = 0; i < words.Count;)
        {
            if (FindName(words, i) is { } name && !(i == nameEnd && name.Entry.Key == "화면") // 「세션 모니터 화면」 의 화면은 창을 부르는 말이다
                && !IsOnlyWork(name, i + name.MatchedWords < words.Count ? words[i + name.MatchedWords] : null))
            {
                var last = words[i + name.MatchedWords - 1];
                var thing = new Thing(name) { Toward = last.EndsWith('로'), Inside = last.EndsWith("에서", StringComparison.Ordinal) };
                if (i == nameEnd && name.Entry.Key is "설정" or "환경설정" && sentence.Things[^1] is { Name: { TakesValue: true, IsValue: false, DataOnly: false } } before)
                {
                    before.NamesSettings = true; // 「글꼴 설정 열어줘」: 앞의 이름은 어느 설정인지를 말한다
                    thing.OfSetting = before.Name.Setting;
                }

                sentence.Things.Add(thing);
                sentence.HasValue |= name.Entry.IsValue;
                i += name.MatchedWords;
                nameEnd = i;
                if (name.Entry.EndsWithRow && i < words.Count && Bare(words[i]) is "수" or "개수")
                {
                    i++; // 「한 번에 가져오는 행 수」
                }

                continue;
            }

            var word = words[i];
            var bare = Bare(word);
            if (AskedVerb(words, i, out var used) is { } asked)
            {
                sentence.Verbs.Add(asked);
                askOnly = true; // 「실행 계획 보나요?」 는 부탁이 아니다. 「어떻게·어디」 와 함께일 때만 쓰는 법을 묻는 말이다
                i += used;
                continue;
            }

            if ((VerbOf(word) ?? DoVerbs.GetValueOrDefault(bare)) is { } verb) // 「확인은 어떻게 해?」
            {
                sentence.Verbs.Add(verb);
            }
            else if (AskWords.Contains(bare) || AskWords.Contains(word))
            {
                sentence.Asks = true;
                sentence.How |= word == "어떻게";
            }
            else if (PlaceWords.Contains(word) || PlaceWords.Contains(bare)) // 「오란다의」「앱의」
            {
                sentence.InApp = true;
            }
            else if (ScreenWords.Contains(bare))
            {
                if (sentence.Things.Count > 0)
                {
                    sentence.Things[^1].OnScreen = true;
                }
                else
                {
                    sentence.HasDataWord = true; // 「메뉴 실행 이력」「새 탭에」
                }
            }
            else if (ValueWords(words, i, sentence) is var count and > 0)
            {
                sentence.HasValue = true;
                sentence.Values.Add(Bare(word));
                i += count;
                valueEnd = words[i - 1].EndsWith('로') ? i : -1;
                continue;
            }
            else if (DoWords.Contains(word))
            {
                // 「초기화 해줘」「크게 해줘」 는 앞의 일을 잇는다. 앞에 일이 없으면(「14로 해줘」) 그 자체가 일이다.
                if (sentence.Verbs.Count == 0)
                {
                    sentence.Verbs.Add(Do);
                }
            }
            else if (AskDoFillers.Contains(word) || AskFillers.Contains(word))
            {
                askOnly = true;
                sentence.AsksToDo |= AskDoFillers.Contains(word);
            }
            else if (!Fillers.Contains(word) && !Fillers.Contains(bare)) // 「기능을」
            {
                if (!DataWords.Contains(bare))
                {
                    return null;
                }

                sentence.HasDataWord = true;
            }

            i++;
        }

        if (sentence.Asks)
        {
            sentence.AsksToDo |= sentence.Verbs.Remove(Do); // 「어떻게 해?」
        }

        sentence.SaysChange = sentence.AsksToDo || sentence.Verbs.Any(v => v is Change or Set or Do); // 아래에서 채워 넣는 일은 말한 것이 아니다
        if (!sentence.Asks && sentence.Verbs.Count == 0 && valueEnd == words.Count && sentence.Things.Any(t => t.Name.Setting))
        {
            sentence.Verbs.Add(Change); // 「글자 크기 16으로」: 새 값까지 말하고 「바꿔줘」 를 줄였다
        }

        return askOnly && !sentence.Asks ? null : sentence;
    }

    /// <summary>제목에서 일을 떼고 남은 조각이 그 자체로 일인데(「실행 취소」 의 실행) 뗀 일이 뒤에 없다: 이름이 아니라 하는 일이다(「설정창 <u>실행</u>」).</summary>
    private static bool IsOnlyWork(Match name, string? next) =>
        name.Entry is { Words: 1, Window: false, Setting: false, Own.Count: > 0 } && DoVerbs.ContainsKey(name.Entry.Key)
        && (next is null || VerbOf(next) is not { } verb || !name.Entry.Own.Contains(verb));

    /// <summary><paramref name="start"/> 에서 시작하는 가장 긴 앱 이름. 띄어쓰기는 달라도 되고 마지막 낱말의 조사는 뗀다.</summary>
    private Match? FindName(List<string> words, int start)
    {
        for (var count = Math.Min(_longestName, words.Count - start); count > 0; count--)
        {
            var head = string.Concat(words.Skip(start).Take(count - 1).Select(Canonical));
            var last = words[start + count - 1];
            if (_names.TryGetValue(head + last, out var exact))
            {
                return new Match(exact, count);
            }

            if (_names.TryGetValue(head + Bare(last), out var found))
            {
                return new Match(found, count);
            }
        }

        return null;
    }

    /// <summary>설정 이름 뒤에 온 새 값이면 그 낱말 수(「D2Coding 으로」 2, 「밝게」 1), 아니면 0.</summary>
    private int ValueWords(List<string> words, int start, Sentence sentence)
    {
        if (!sentence.Things.Any(t => t.Name.TakesValue))
        {
            return 0;
        }

        var word = words[start];
        if (_values.Contains(word))
        {
            return start + 1 < words.Count && words[start + 1] is "로" or "으로" ? 2 : 1;
        }

        if (word.EndsWith('로') && _values.Contains(Bare(word)))
        {
            return 1;
        }

        return LatinValuePattern().IsMatch(word) && !DataWords.Contains(word) && start + 1 < words.Count && words[start + 1] is "로" or "으로" ? 2 : 0;
    }

    /// <summary>하는 일이면 그 줄기. 부탁(「열어줘」)·방법(「여는」)·이름(「열기」) 꼴을 같은 줄기로 본다.</summary>
    private static string? VerbOf(string word)
    {
        if (VerbTable.TryGetValue(word, out var exact))
        {
            return exact;
        }

        foreach (var end in AskTails)
        {
            if (word.EndsWith(end, StringComparison.Ordinal) && RequestForms.TryGetValue(word[..^end.Length], out var requested))
            {
                return requested;
            }
        }

        if (DoTailPattern().Match(word) is { Success: true } tail)
        {
            var noun = word[..tail.Index];
            return noun == Set ? Set : DoVerbs.GetValueOrDefault(noun);
        }

        return DoVerbs.GetValueOrDefault(word);
    }

    /// <summary>
    /// 묻는 꼴의 하는 일이면 그 줄기와 쓴 낱말 수: 「보나요·보니」, 「봅니까·닫습니까」, 「볼 수 있어요」. 끝을 떼어 「~는」 꼴(보는·닫는·변경하는)로 돌려 찾는다.
    /// </summary>
    private static string? AskedVerb(List<string> words, int start, out int used)
    {
        var word = words[start];
        used = 1;
        if (start + 2 < words.Count && words[start + 1] == "수" && words[start + 2].StartsWith('있'))
        {
            used = 3;
            return WithoutFinal(word, 'ㄹ') is { } able ? VerbOf(able + "는") : null;
        }

        if (word.EndsWith("니까", StringComparison.Ordinal))
        {
            return WithoutFinal(word[..^2], 'ㅂ') is { } formal ? VerbOf(formal + "는") : null;
        }

        return AskEndingPattern().Match(word) is { Success: true, Index: > 0 } ending ? VerbOf(word[..ending.Index] + "는") : null;
    }

    /// <summary>마지막 글자의 받침 ㄹ·ㅂ 을 뗀 줄기(「볼」 → 「보」, 「엽」 → 「여」). 받침 있는 줄기에 붙는 「을·습」 은 글자째 뗀다(「닫을·닫습」 → 「닫」). 그 받침이 아니면 null.</summary>
    private static string? WithoutFinal(string word, char final)
    {
        const int FirstSyllable = 0xAC00, LastSyllable = 0xD7A3, Finals = 28, Rieul = 8, Bieup = 17;
        var index = final == 'ㄹ' ? Rieul : Bieup;
        if (word.Length == 0 || word[^1] is < (char)FirstSyllable or > (char)LastSyllable || (word[^1] - FirstSyllable) % Finals != index)
        {
            return null;
        }

        return word[^1] is '을' or '습' ? word[..^1] : word[..^1] + (char)(word[^1] - index);
    }

    /// <summary>이름 속 낱말을 견줄 꼴: 일이면 줄기(「가져올」·「가져오는」 → 「가져오」), 아니면 그대로.</summary>
    private static string Canonical(string word) => VerbOf(word) ?? word;

    /// <summary>끝의 조사를 뗀 낱말. 떼면 남는 것이 없으면 그대로.</summary>
    private static string Bare(string word)
    {
        var bare = ParticlePattern().Replace(word, string.Empty);
        return bare.Length == 0 ? word : bare;
    }

    /// <summary>
    /// 글을 낱말로 나눈다. 같은 뜻의 말은 하나로 바꾸고(「Lock」 → 「락」), 한글과 다른 글자 사이도 나눈다(「D2Coding으로」).
    /// 여러 줄이거나 SQL·코드에 쓰는 글자가 있으면 null.
    /// </summary>
    private static List<string>? Tokens(string text)
    {
        if (CodePattern().IsMatch(text))
        {
            return null;
        }

        var normalized = text.Normalize().ToLowerInvariant();
        foreach (var (pattern, replacement) in Synonyms)
        {
            normalized = pattern.Replace(normalized, replacement);
        }

        return [.. WordPattern().Matches(normalized).Select(m => m.Value.Replace("/", string.Empty, StringComparison.Ordinal).Trim('.', '-')).Where(w => w.Length > 0)];
    }

    // ---- 이름 모으기 ----

    private void AddTitle(string title)
    {
        if (title.Contains('{', StringComparison.Ordinal))
        {
            return; // 「행 {0}개 복사」: 수가 들어가는 제목은 수 없는 제목이 따로 있다
        }

        var name = title.Split(':')[0]; // 「단축키 프리셋: Orange 5」
        if (Tokens(ParenthesisPattern().Replace(name, " ")) is not { Count: > 0 } words || words[^1].EndsWith('로'))
        {
            return; // 「대문자로」: 물건 이름이 아니다
        }

        var own = TakeVerbs(words, name);
        if (words.Count == 0)
        {
            return; // 「저장」「복사」 처럼 일만 있는 제목
        }

        var entry = Entry(words);
        entry.Own.UnionWith(own);
        entry.Window |= own.Count == 0 && !(words.Count == 1 && WorkTitles.Contains(words[0]));
        if (own.Count == 0 && words[0] == "새")
        {
            entry.Own.Add(Make); // 「새 작업 공간 만들어줘」
        }
    }

    private void AddSetting(string setting)
    {
        if (Tokens(ParenthesisPattern().Replace(setting, " ")) is not { Count: > 0 } words)
        {
            return;
        }

        var own = TakeVerbs(words, setting);
        if (words.Count == 0 || words[^1].EndsWith('로') || DataWords.IsSupersetOf(words))
        {
            return; // 「영어로 바꿔」「보관 기간」: 데이터 이야기와 가를 수 없다
        }

        if (own.All(v => v is TurnOn or TurnOff))
        {
            Entry(words).Setting = true;
        }
        else
        {
            Entry(words).Automatic.UnionWith(own); // 「자동 저장」「업데이트 확인」: 일을 떼고 남은 「자동」「업데이트」 는 설정 이름이 아니다
        }
    }

    /// <summary>
    /// 끝에 붙은 일을 떼어 돌려준다(「매퍼 폴더 열기」 → 열). 일 하나만 떼고, 짝으로 적은 것(「자동 커밋 켜기/끄기」)만 둘을 뗀다
    /// — 더 떼면 「테이블 편집 켜기·끄기」 에서 「테이블」 만 남는다.
    /// </summary>
    private static HashSet<string> TakeVerbs(List<string> words, string name)
    {
        var verbs = new HashSet<string>(StringComparer.Ordinal);
        var most = name.Contains('/', StringComparison.Ordinal) || name.Contains('·', StringComparison.Ordinal) ? 2 : 1;
        while (words.Count > 0 && verbs.Count < most && VerbOf(words[^1]) is { } verb)
        {
            verbs.Add(verb);
            words.RemoveAt(words.Count - 1);
        }

        return verbs;
    }

    private AppName Entry(List<string> words)
    {
        var key = string.Concat(words.Take(words.Count - 1).Select(Canonical)) + words[^1];
        if (!_names.TryGetValue(key, out var entry))
        {
            _names[key] = entry = new AppName(
                key,
                words.Count,
                EndsWithRow: words.Count > 1 && words[^1] == "행",
                EndsWithData: DataWords.Contains(words[^1]))
            {
                DataOnly = words.All(w => DataWords.Contains(w) || DataWords.Contains(Bare(w))) || (words.Count == 1 && key != "화면" && ScreenWords.Contains(key)),
            };
        }

        return entry;
    }

    /// <summary>앱 이름 하나.</summary>
    private sealed record AppName(string Key, int Words, bool EndsWithRow, bool EndsWithData)
    {
        /// <summary>데이터 이야기에도 쓰는 낱말뿐이거나 흔히 쓰는 이름이다(「언어」).</summary>
        public bool DataOnly { get; set; }

        public bool Window { get; set; }

        public bool Setting { get; set; }

        public bool Size { get; set; }

        /// <summary>이 설정에만 있는 값. 데이터 이야기에도 쓰는 이름을 이 값으로 바꾸라고 하면 앱 물건이다.</summary>
        public HashSet<string> OwnValues { get; } = new(StringComparer.Ordinal);

        /// <summary>제목에 붙어 있던 일(「매퍼 폴더 열기」 의 열).</summary>
        public HashSet<string> Own { get; } = new(StringComparer.Ordinal);

        /// <summary>앱이 알아서 하는 일(「시작할 때 업데이트 확인」 의 확인). 그 일을 켜고 끌 수 있다.</summary>
        public HashSet<string> Automatic { get; } = new(StringComparer.Ordinal);

        /// <summary>이름이 설정·창·화면으로 끝나 그 말이 곧 화면을 부른다(「환경설정」「바인드 변수 창」). 그 낱말 하나뿐인 이름(「설정」「창」)은 아니다.</summary>
        public bool NamesScreen => Words > 1 ? ScreenSuffixes.Any(x => Key.EndsWith(x, StringComparison.Ordinal)) : Key.Length > 2 && Key.EndsWith("설정", StringComparison.Ordinal);

        /// <summary>이름이 곧 새 값이다(「어둡게」).</summary>
        public bool IsValue { get; set; }

        /// <summary>새 값을 받는다. 「화면」 은 「화면 어둡게」 로 테마를, 「글자」 는 「글자 16 으로」 로 글자 크기를 부른다.</summary>
        public bool TakesValue => Setting || Size;
    }

    private sealed record Match(AppName Entry, int MatchedWords);

    private sealed class Thing(Match match)
    {
        public AppName Name { get; } = match.Entry;

        /// <summary>바로 뒤에 「창·화면·메뉴」 가 왔다.</summary>
        public bool OnScreen { get; set; }

        /// <summary>바로 뒤의 「설정」 이 어느 설정인지를 말하는 이름이다(「<u>글꼴</u> 설정 열어줘」).</summary>
        public bool NamesSettings { get; set; }

        /// <summary>이 「설정」 앞에 설정 이름이 왔다(「글꼴 <u>설정</u> 보여줘」).</summary>
        public bool OfSetting { get; set; }

        /// <summary>「~로」 가 붙었다(「어두운 테마로」).</summary>
        public bool Toward { get; init; }

        /// <summary>「~에서」 가 붙었다(「환경설정에서 테마 바꿔줘」).</summary>
        public bool Inside { get; init; }
    }

    private sealed class Sentence
    {
        public List<Thing> Things { get; } = [];

        public List<string> Verbs { get; } = [];

        public bool Asks { get; set; }

        /// <summary>「어디·방법」 이 아니라 「어떻게」 로 물었다.</summary>
        public bool How { get; set; }

        /// <summary>「하다」 로 물었다(「어떻게 해요?」).</summary>
        public bool AsksToDo { get; set; }

        public bool InApp { get; set; }

        public bool HasValue { get; set; }

        /// <summary>말한 새 값(조사를 뗀 낱말).</summary>
        public HashSet<string> Values { get; } = new(StringComparer.Ordinal);

        /// <summary>바꾸는 일(바꾸다·설정하다·하다)을 말했다.</summary>
        public bool SaysChange { get; set; }

        public bool HasDataWord { get; set; }

        /// <summary>앱 물건이 분명한가. 데이터 이야기에도 쓰는 이름은 화면·앱을 함께 말했거나 앱에만 하는 일일 때만. 설정 이름이면 「설정에서」 나 그 설정에만 있는 값으로 바꾸라는 말도 된다.</summary>
        public bool IsAppThing(Thing thing) => !thing.Name.DataOnly || thing.OnScreen || InApp || Verbs.Contains(Open) || Verbs.Contains(TurnOn)
            || (SaysChange && Values.Overlaps(thing.Name.OwnValues))
            || (thing.Name.Setting && Things.Any(t => t is { Inside: true, Name.Key: "설정" or "환경설정" }));
    }

    private static HashSet<string> Split(string words) => new(words.Split(' '), StringComparer.Ordinal);

    private static readonly Dictionary<string, string> RequestForms = VerbForms.Select(v => v.Split('|'))
        .SelectMany(v => v[1].Split(',').Select(form => (Form: form, Stem: v[0]))).ToDictionary(v => v.Form, v => v.Stem, StringComparer.Ordinal);

    private static readonly Dictionary<string, string> VerbTable = VerbForms.Select(v => v.Split('|'))
        .SelectMany(v => v[1].Split(',').Concat(v[2].Split(',')).Select(form => (Form: form, Stem: v[0])))
        .DistinctBy(v => v.Form).ToDictionary(v => v.Form, v => v.Stem, StringComparer.Ordinal);

    /// <summary>같은 뜻의 말. 이름과 글에 똑같이 쓴다.</summary>
    private static readonly (Regex Pattern, string Replacement)[] Synonyms =
    [
        (new Regex(@"(?<![a-z])lock(?![a-z])", RegexOptions.CultureInvariant), "락"),
        (new Regex(@"(?<![a-z])excel(?![a-z])", RegexOptions.CultureInvariant), "엑셀"),
        (new Regex(@"(?<![a-z])mybatis(?![a-z])", RegexOptions.CultureInvariant), "마이바티스"),
        (new Regex("에디터", RegexOptions.CultureInvariant), "편집기"),
        (new Regex("폰트|글씨체", RegexOptions.CultureInvariant), "글꼴"),
        (new Regex("글씨", RegexOptions.CultureInvariant), "글자"),
        (new Regex("글꼴 크기", RegexOptions.CultureInvariant), "글자 크기"),
        (new Regex("워크스페이스", RegexOptions.CultureInvariant), "작업 공간"),
        (new Regex("히스토리", RegexOptions.CultureInvariant), "이력"),
        (new Regex("모니터링", RegexOptions.CultureInvariant), "모니터"), // 「세션 모니터링 열어줘」(사용자 제보 2026-12-18)
        (new Regex("다크모드", RegexOptions.CultureInvariant), "다크 모드"),
        (new Regex("새로 고침", RegexOptions.CultureInvariant), "새로고침"),
        (new Regex(@"(줄|주실) 수 있(어요?|나요?|니|을까요?|습니까)(?![가-힣])", RegexOptions.CultureInvariant), "줘"),
        (new Regex(@"주(세요|십시오|시죠|실래요?|시겠어요?|시겠습니까)(?![가-힣])", RegexOptions.CultureInvariant), "줘"),
        (new Regex(@"는법", RegexOptions.CultureInvariant), "는 법"),
    ];

    /// <summary>여러 줄이거나 SQL·코드에 쓰는 글자.</summary>
    [GeneratedRegex(@"[\r\n;=*<>`|\\@$&{}\[\]_]", RegexOptions.CultureInvariant)]
    private static partial Regex CodePattern();

    [GeneratedRegex(@"[가-힣]+|[^\s가-힣\p{P}\p{S}][^\s가-힣,?!~…'""()「」“”‘’·:]*", RegexOptions.CultureInvariant)]
    private static partial Regex WordPattern();

    [GeneratedRegex(@"\([^)]*\)", RegexOptions.CultureInvariant)]
    private static partial Regex ParenthesisPattern();

    [GeneratedRegex("(에서는|에서|으로|에는|은|는|이|가|을|를|도|만|의|에|로)$", RegexOptions.CultureInvariant)]
    private static partial Regex ParticlePattern();

    /// <summary>부탁하는 꼴 뒤에 붙는 끝(「열어<u>줘</u>」「봐<u>요</u>」). 높임말은 <see cref="Synonyms"/> 가 「줘」 로 바꿔 둔다.</summary>
    private static readonly string[] AskTails = ["줘", "줘요", "줄래", "줄래요", "주라", "봐", "봐요", "봐줘", "요", "라", "놔", "버려"];

    /// <summary>묻는 끝(「보<u>나요</u>」).</summary>
    [GeneratedRegex("(나요?|니|냐)$", RegexOptions.CultureInvariant)]
    private static partial Regex AskEndingPattern();

    [GeneratedRegex("(해줘요?|해줄래요?|해봐|해요?|해라|하기|하는|하려면|하고|하면|하게|하자|할래|한|할|시켜줘?)$", RegexOptions.CultureInvariant)]
    private static partial Regex DoTailPattern();

    /// <summary>글꼴 이름·숫자·비율 같은 값.</summary>
    [GeneratedRegex(@"^[a-z0-9][a-z0-9.%+-]*$", RegexOptions.CultureInvariant)]
    private static partial Regex LatinValuePattern();
}
