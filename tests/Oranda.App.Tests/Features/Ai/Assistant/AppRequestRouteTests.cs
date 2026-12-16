using Oranda.App.Features.Ai.Assistant;
using Oranda.App.Features.Localization;
using Oranda.App.Tests.Shell;
using Oranda.Core.Shell;

namespace Oranda.App.Tests.Features.Ai.Assistant;

/// <summary>
/// 위키를 켠 대화에서 앱 요청을 가르는 규칙(설계 2026-12-16 ai-menu-help §3.5). 이름은 앱이 실제로 등록한 명령·도구 창·설정에서 온다.
/// SQL 질문을 빼앗는 쪽이 더 나쁘므로 거짓 줄이 참 줄보다 많다.
/// </summary>
public class AppRequestRouteTests
{
    private static readonly AppRequestRoute Route = AppRequestNames.CreateRoute(new Services(new()
    {
        [typeof(ICommandRegistry)] = ShellTestHelpers.CreateCommandRegistry(),
        [typeof(IToolPanelRegistry)] = ShellTestHelpers.CreatePanelRegistry(),
    }));

    /// <summary>계획의 목록(phrases.md 「Routing: app request = true」). 줄을 고치거나 빼지 않는다.</summary>
    [Theory]
    [InlineData("락 모니터 열어줘")]
    [InlineData("글자 좀 키워줘")]
    [InlineData("다크 모드로 바꿔줘")]
    [InlineData("실행 계획은 어떻게 봐?")]
    [InlineData("세션 모니터 띄워줘")]
    [InlineData("설정 창 열어줘")]
    [InlineData("단축키 어디서 바꿔?")]
    [InlineData("편집기 글꼴을 D2Coding 으로 바꿔줘")]
    [InlineData("결과를 엑셀로 내보내는 방법 알려줘")]
    [InlineData("레이아웃 초기화해줘")]
    [InlineData("업데이트 확인해줘")]
    [InlineData("MyBatis 매퍼 폴더 열어줘")]
    [InlineData("접속 관리자 열어")]
    [InlineData("이력 창 어디 있어?")]
    [InlineData("한 번에 가져오는 행 수 늘려줘")]
    [InlineData("Oranda 에서 테이블 정의서 만드는 법")]
    [InlineData("자동 커밋 켜는 방법")]
    [InlineData("메뉴에서 데이터 복사 어디 있어?")]
    [InlineData("스키마 브라우저 보여줘")]
    [InlineData("도움말 열어줘")]
    public void Planned_app_requests_go_to_the_app(string text) => Assert.True(Route.IsAppRequest(text), text);

    /// <summary>계획의 목록(phrases.md 「Routing: app request = false」). 줄을 고치거나 빼지 않는다.</summary>
    [Theory]
    [InlineData("주문 목록 보여줘")]
    [InlineData("10번 부서 사원 찾아줘")]
    [InlineData("어제 변경된 계획 조회해줘")]
    [InlineData("설정 테이블에서 사용 여부가 Y 인 것")]
    [InlineData("부서별 평균 급여 알려줘")]
    [InlineData("이력 테이블에서 최근 한 달 변경 건 뽑아줘")]
    [InlineData("접속 로그 테이블에서 어제 로그인한 사용자 목록")]
    [InlineData("락 이력 테이블 컬럼 설명해줘")]
    [InlineData("설비별 가동 시간 합계 쿼리 만들어줘")]
    [InlineData("커밋된 주문만 세어줘")]
    [InlineData("글꼴 코드 테이블 조인해서 이름 붙여줘")]
    [InlineData("생산 계획 대비 실적 비교하는 SQL 작성해줘")]
    [InlineData("작업 공간 예약 현황 조회해줘")]
    [InlineData("모니터 재고 수량이 10개 이하인 품목")]
    [InlineData("메뉴 권한이 없는 사용자 찾아줘")]
    [InlineData("업데이트 일시가 오늘인 행 보여줘")]
    [InlineData("그거 부서 이름도 같이 나오게 해줘")]
    [InlineData("두 번째 쿼리에 날짜 조건 넣어줘")]
    [InlineData("EMP 테이블에 인덱스 뭐 있어?")]
    [InlineData("단축 번호가 중복인 거래처 찾아줘")]
    public void Planned_sql_questions_stay_where_they_were(string text) => Assert.False(Route.IsAppRequest(text), text);

    [Theory]
    [InlineData("접속 관리자 좀 열어주세요")]
    [InlineData("락모니터 띄워줘")]
    [InlineData("Lock 모니터 열어줄래?")]
    [InlineData("Lock 모니터는 어디서 열어?")]
    [InlineData("SQL 모니터 보여줘")]
    [InlineData("매퍼 폴더 여는 법")]
    [InlineData("메시지 창 보여줘")]
    [InlineData("출력 창 닫아줘")]
    [InlineData("환경설정 열어줘")]
    [InlineData("어두운 테마로 바꿔줘")]
    [InlineData("테마 바꿔줘")]
    [InlineData("테마를 밝게 바꿔줘")]
    [InlineData("화면 어둡게 해줘")]
    [InlineData("글자 크게 해줘")]
    [InlineData("글씨 크기 14로 바꿔줘")]
    [InlineData("에디터 폰트 크기를 16pt 로 키워줘")]
    [InlineData("화면 전체 글자 크기 키워줘")]
    [InlineData("그리드 글자 크기 줄여줘")]
    [InlineData("탭 너비 4로 설정해줘")]
    [InlineData("언어를 영어로 바꿔줘")]
    [InlineData("자동 커밋 켜줘")]
    [InlineData("변경 추적 꺼줘")]
    [InlineData("업데이트 확인은 어떻게 해?")]
    [InlineData("단축키 목록 보여줘")]
    [InlineData("데이터 복사 창 열어줘")]
    [InlineData("객체 검색 창 열어줘")]
    [InlineData("튜닝 도우미 열어줘")]
    [InlineData("테이블 정의서는 어떻게 만들어?")]
    [InlineData("명령 팔레트는 어디서 열어?")]
    [InlineData("DB 정보 창 열어줘")]
    [InlineData("닫은 탭 다시 열어줘")]
    [InlineData("새 작업 공간 만들어줘")]
    [InlineData("작업 공간 이름 바꿔줘")]
    [InlineData("비밀번호 변경하는 방법 알려줘")]
    [InlineData("접속 끊어줘")]
    [InlineData("단축키 바꾸고 싶어")]
    [InlineData("레이아웃 원래대로 돌려줘")]
    [InlineData("AI 설정 열어줘")]
    [InlineData("MyBatis 작업 공간으로 바꾸는 방법")]
    [InlineData("워크스페이스 저장해줘")]
    [InlineData("편집기 글자 16 으로 키워줘")]
    [InlineData("화면 전체를 125% 로 키워줘")]
    [InlineData("고대비로 해줘")]
    [InlineData("테이블 정의서 만들어줘")]
    [InlineData("AI 챗은 어떻게 써?")]
    [InlineData("환경설정에서 테마 바꿔줘")]
    [InlineData("메뉴에서 이력 열어줘")]
    [InlineData("세션 모니터 화면 보여줘")]
    [InlineData("언어 바꿔줘")]
    [InlineData("실행 계획 창 닫아줘")]
    public void Other_ways_to_ask_for_an_app_thing_also_work(string text) => Assert.True(Route.IsAppRequest(text), text);

    /// <summary>앱 이름과 겹치는 데이터 말, SQL 을 고쳐 달라는 말, 물건이나 일이 빠진 말.</summary>
    [Theory]
    [InlineData("바인드 값 바꿔줘")]
    [InlineData("바인드 변수 바꿔줘")]
    [InlineData("오름차순 정렬해줘")]
    [InlineData("오름차순으로 정렬해줘")]
    [InlineData("다시 실행해줘")]
    [InlineData("실행해줘")]
    [InlineData("오류 고쳐줘")]
    [InlineData("새 쿼리 만들어줘")]
    [InlineData("새 테이블 만들어줘")]
    [InlineData("영어로 바꿔줘")]
    [InlineData("컬럼명을 영어로 바꿔줘")]
    [InlineData("대문자로 바꿔줘")]
    [InlineData("소문자로 바꿔줘")]
    [InlineData("페이지 크기 바꿔줘")]
    [InlineData("보관 기간 바꿔줘")]
    [InlineData("최대 개수 바꿔줘")]
    [InlineData("글자 수 늘려줘")]
    [InlineData("글자 수 세어줘")]
    [InlineData("이 쿼리 튜닝해줘")]
    [InlineData("이 문장 튜닝해줘")]
    [InlineData("SQL 점검해줘")]
    [InlineData("SQL 설명해줘")]
    [InlineData("새 탭에 열어줘")]
    [InlineData("새 탭으로 열어줘")]
    [InlineData("편집기에 넣어줘")]
    [InlineData("NULL 인 행만 보여줘")]
    [InlineData("행 수 보여줘")]
    [InlineData("행 수 늘려줘")]
    [InlineData("조회 결과 보여줘")]
    [InlineData("결과 보여줘")]
    [InlineData("이력 보여줘")]
    [InlineData("세션 보여줘")]
    [InlineData("테이블 통계 보여줘")]
    [InlineData("테이블 목록 보여줘")]
    [InlineData("열 순서 바꿔줘")]
    [InlineData("컬럼 이름 바꿔줘")]
    [InlineData("DDL 보여줘")]
    [InlineData("인덱스 후보 알려줘")]
    [InlineData("테이블 만드는 방법 알려줘")]
    [InlineData("인덱스 어떻게 만들어?")]
    [InlineData("조인 어떻게 바꿔?")]
    [InlineData("실행 계획이 왜 이래?")]
    [InlineData("실행 계획 테이블 보여줘")]
    [InlineData("실행 이력 테이블 어디 있어?")]
    [InlineData("설정 테이블 보여줘")]
    [InlineData("설정 값 보여줘")]
    [InlineData("메뉴 테이블 보여줘")]
    [InlineData("접속 이력 보여줘")]
    [InlineData("모니터 재고 보여줘")]
    [InlineData("모니터 주문 어디서 조회해?")]
    [InlineData("화면 코드 보여줘")]
    [InlineData("테마 코드 테이블 보여줘")]
    [InlineData("언어 코드로 바꿔줘")]
    [InlineData("단축 번호 바꿔줘")]
    [InlineData("글꼴별 매출 보여줘")]
    [InlineData("커밋해줘")]
    [InlineData("주석 달아줘")]
    [InlineData("그걸로 바꿔줘")]
    [InlineData("거기서 부서만 바꿔줘")]
    [InlineData("날짜를 어제로 바꿔줘")]
    [InlineData("이력에서 주문 보여줘")]
    [InlineData("설비 모니터 이력 보여줘")]
    [InlineData("엑셀 업로드 이력 보여줘")]
    [InlineData("락 걸린 주문 보여줘")]
    [InlineData("접속 관리자 이름 보여줘")]
    [InlineData("업데이트 안 된 주문 어디 있어?")]
    [InlineData("도움말 테이블에서 제목 보여줘")]
    [InlineData("레이아웃 코드가 A 인 설비 찾아줘")]
    [InlineData("작업 공간별 예약 건수")]
    [InlineData("프로필 테이블 열어줘")]
    [InlineData("어디 있어?")]
    [InlineData("열어줘")]
    [InlineData("어떻게 해?")]
    [InlineData("락")]
    [InlineData("설정")]
    [InlineData("SELECT * FROM emp")]
    [InlineData("접속 로그 보여줘")]
    [InlineData("접속자 목록 보여줘")]
    [InlineData("실행 시간 보여줘")]
    [InlineData("실행 결과 보여줘")]
    [InlineData("실행 건수 알려줘")]
    [InlineData("업데이트 이력 보여줘")]
    [InlineData("설정 이력 어디 있어?")]
    [InlineData("메뉴 이름 바꿔줘")]
    [InlineData("메뉴 목록 보여줘")]
    [InlineData("메뉴 이력 보여줘")]
    [InlineData("메뉴 실행 이력 보여줘")]
    [InlineData("화면 실행 이력 보여줘")]
    [InlineData("접속 실행 이력 보여줘")]
    [InlineData("메뉴 권한 어디 있어?")]
    [InlineData("레이아웃 목록 보여줘")]
    [InlineData("템플릿 목록 보여줘")]
    [InlineData("새 데이터 보여줘")]
    [InlineData("테이블 정의 보여줘")]
    [InlineData("테이블 설명 보여줘")]
    [InlineData("프로시저 실행해줘")]
    [InlineData("세션 종료해줘")]
    [InlineData("객체 정보 보여줘")]
    [InlineData("DB 링크 보여줘")]
    [InlineData("화면 목록 보여줘")]
    [InlineData("화면 이름 바꿔줘")]
    [InlineData("글자 10으로 늘려줘")]
    [InlineData("이 값으로 바꿔줘")]
    [InlineData("실행 계획 인덱스 타게 바꿔줘")]
    [InlineData("세션 어디 있어?")]
    [InlineData("이력 어떻게 봐?")]
    [InlineData("데이터 어떻게 지워?")]
    [InlineData("행 어떻게 지워?")]
    [InlineData("실행 이력 건수 알려줘")]
    [InlineData("위키 쿼리 보여줘")]
    [InlineData("위키에서 찾아줘")]
    [InlineData("접속 이름 바꿔줘")]
    [InlineData("비밀번호 컬럼 바꿔줘")]
    [InlineData("언어 컬럼 바꿔줘")]
    [InlineData("테마 이름 바꿔줘")]
    [InlineData("모니터 테이블 열어줘")]
    [InlineData("작업 목록 보여줘")]
    [InlineData("사원 이력 창 보여줘")]
    [InlineData("쿼리 결과를 사원 번호로 정렬하는 방법 알려줘")]
    [InlineData("결과를 행으로 바꾸는 방법 알려줘")]
    [InlineData("10으로 바꿔줘")]
    [InlineData("두 번째 걸로 해줘")]
    [InlineData("")]
    [InlineData("   ")]
    public void Anything_doubtful_is_not_an_app_request(string text) => Assert.False(Route.IsAppRequest(text), text);

    [Fact]
    public void Text_of_several_lines_or_a_long_text_is_a_question_with_details()
    {
        Assert.False(Route.IsAppRequest("락 모니터 열어줘\n그리고 주문도"));
        Assert.False(Route.IsAppRequest("락 모니터 열어줘\n세션 모니터 열어줘"));
        Assert.False(Route.IsAppRequest(string.Join(' ', Enumerable.Repeat("락 모니터 열어줘", 10))));
    }

    /// <summary>한국어 제목이 없는 명령·도구 창은 갈래가 조용히 모르게 된다.</summary>
    [Fact]
    public void Every_registered_command_and_panel_has_a_korean_title_to_learn()
    {
        var keys = ShellTestHelpers.CreateCommandRegistry().Commands.Select(c => "Cmd." + c.Id)
            .Concat(ShellTestHelpers.CreatePanelRegistry().Panels.Where(p => !p.DevBuildOnly).Select(p => "Panel." + p.Id)).ToList();

        Assert.NotEmpty(keys);
        Assert.Empty(keys.Where(key => StringCatalog.Get("ko", key) is null));
    }

    [Fact]
    public void Setting_names_are_known_even_without_the_shell()
    {
        var route = AppRequestNames.CreateRoute(new Services([]));

        Assert.True(route.IsAppRequest("테마 바꿔줘"));
        Assert.False(route.IsAppRequest("매퍼 폴더 열어줘")); // 명령 제목은 레지스트리에서 온다
    }

    private sealed class Services(Dictionary<Type, object> map) : IServiceProvider
    {
        public object? GetService(Type serviceType) => map.GetValueOrDefault(serviceType);
    }
}
