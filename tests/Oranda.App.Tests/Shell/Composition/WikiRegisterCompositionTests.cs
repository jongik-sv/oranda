using Oranda.App.Features.Ai.Wiki;
using Oranda.App.Features.Ai.Wiki.Register;
using Oranda.App.Shell.Composition;
using Oranda.Core.Ai.Wiki;
using Oranda.Core.Ai.Wiki.Register;

namespace Oranda.App.Tests.Shell.Composition;

/// <summary>
/// 조립 시험: 실제 컨테이너가 만든 「위키에 등록…」 흐름과 등록 서비스에 선택 인자가 모두 들어 있다.
/// ServiceContainer 는 등록 안 된 선택 인자에 null 을 넣으므로, 등록이 빠지면 가림·위키 사용 확인 없이(또는 채우기·이름 없이) 조용히 돈다.
/// </summary>
public class WikiRegisterCompositionTests
{
    [Fact]
    public void Real_container_wires_the_register_flow_and_service()
    {
        var dir = Path.Combine(Path.GetTempPath(), "oranda-wikireg-" + Guid.NewGuid().ToString("N"));
        using var container = AppComposition.Create(new AppCompositionOptions { DataDirectory = dir });

        var flow = container.GetService<WikiRegisterFlow>();
        Assert.NotNull(flow);
        var wiring = flow.Wiring;
        Assert.True(wiring.Service, "등록 서비스");
        Assert.True(wiring.Runner, "위키 실행기");
        Assert.True(wiring.Masker, "리터럴 가림");
        Assert.True(wiring.Git, "로컬 git");
        Assert.True(wiring.Connections, "접속 저장소");
        Assert.True(wiring.Consent, "위키 사용 확인");
        Assert.True(flow.HasOrigins, "위키 탭 기억");
        Assert.True(flow.HasTables, "DB 테이블 정보 읽기");

        var origins = container.GetService<Oranda.App.Features.Ai.Tuning.WikiTabOrigins>();
        Assert.NotNull(origins);
        Assert.Same(origins, container.GetService<Oranda.App.Features.Ai.Tuning.WikiTabOrigins>()); // 하나만(탭을 연 곳과 등록하는 곳이 같은 기억을 본다)
        Assert.True(origins.HasDialogs, "등록 제안 알림");

        var service = container.GetService<WikiRegisterService>();
        Assert.NotNull(service);
        Assert.Equal("LocalGit", service.Wiring.Git.GetType().Name);
        Assert.IsAssignableFrom<IWikiAgentRunner>(service.Wiring.Runner);
        Assert.Same(container.GetService<ILocalGit>(), service.Wiring.Git);
    }

    [Fact]
    public void Real_container_wires_the_team_share_service()
    {
        var dir = Path.Combine(Path.GetTempPath(), "oranda-teamshare-" + Guid.NewGuid().ToString("N"));
        using var container = AppComposition.Create(new AppCompositionOptions { DataDirectory = dir });

        var service = container.GetService<Oranda.App.Features.Ai.Wiki.Team.TeamShareService>();
        Assert.NotNull(service);
        var wiring = service.Wiring;
        Assert.Equal("TeamGit", wiring.Git.GetType().Name);
        Assert.Same(container.GetService<ITeamGit>(), wiring.Git);
        Assert.NotNull(wiring.Processes);
        Assert.IsAssignableFrom<IWikiAgentRunner>(wiring.Agent);
        Assert.Equal(Path.Combine(dir, "team-wiki"), wiring.Paths.TeamWikiDirectory);
        Assert.NotNull(wiring.Consent);
        Assert.NotNull(wiring.LocalGit);

        var marks = Assert.IsType<Oranda.App.Features.Ai.Wiki.Team.RegisterShareMarks>(wiring.Marks);
        Assert.Same(container.GetService<WikiRegisterService>(), marks.Service); // 등록 서비스와 같은 업무 잠금
    }

    [Fact]
    public void Real_container_wires_the_wiki_lint_flow()
    {
        var dir = Path.Combine(Path.GetTempPath(), "oranda-wikilint-" + Guid.NewGuid().ToString("N"));
        using var container = AppComposition.Create(new AppCompositionOptions { DataDirectory = dir });

        var flow = container.GetService<WikiLintFlow>();
        Assert.NotNull(flow);
        var wiring = flow.Wiring;
        Assert.True(wiring.Runner, "위키 실행기");
        Assert.True(wiring.Connections, "접속 저장소");
        Assert.True(wiring.Consent, "위키 사용 확인");
    }
}
