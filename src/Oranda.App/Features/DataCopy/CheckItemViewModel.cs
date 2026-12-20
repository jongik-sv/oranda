using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using Oranda.App.Features.Localization;
using Oranda.App.ViewModels;
using Oranda.Core.Execution;
using Oranda.Core.Transfer.Copy;

namespace Oranda.App.Features.DataCopy;

/// <summary>점검 결과 한 줄.</summary>
public sealed class CheckItemViewModel
{
    // PrecheckRules·CopyPrecheckService 가 만드는 CheckItem 코드 → 한국어 이름(영어는 Resources/literals-en.json).
    private static readonly Dictionary<string, string> CodeNames = new(StringComparer.Ordinal)
    {
        ["ChildRowsMayBlock"] = "자식 행이 지우기를 막음",
        ["ColumnNotInTarget"] = "대상에 없는 열",
        [CopyCheckCodes.CreateBlocked] = "없으면 만들기 막힘",
        ["ParentWillBeCreated"] = "부모 테이블을 새로 만들어 범위를 못 지움",
        [CopyCheckCodes.CreateNoPrivilege] = "없으면 만들기 권한 없음",
        [CopyCheckCodes.CreateTable] = "없으면 테이블 만들기",
        [CopyCheckCodes.EmptyPeriod] = "빈 기간",
        ["FkCycle"] = "외래키 순환",
        ["IdentityAlways"] = "IDENTITY 열",
        ["MaskedColumns"] = "마스킹 열",
        ["MaskOnKey"] = "키 열 마스킹",
        ["NarrowerType"] = "대상 열이 좁음",
        ["NoPrimaryKey"] = "기본키 없음",
        [CopyCheckCodes.OtherOwnerTargets] = "다른 계정 테이블에 씀",
        ["ParentExcluded"] = "부모 테이블 제외",
        ["ReadConsistency"] = "같은 시점 읽기",
        ["RecreateBlocked"] = "다시 만들기 막힘",
        ["RecreateNoPrivilege"] = "다시 만들기 권한 없음",
        ["RecreateNotAllowed"] = "다시 만들기 쓸 수 없음",
        ["RecreateTable"] = "테이블 다시 만들기",
        ["RuleInvalid"] = "규칙 오류",
        ["SameSourceTarget"] = "원본과 대상이 같음",
        ["SequenceGap"] = "시퀀스",
        ["SourceNoSelect"] = "원본 읽기 권한 없음",
        [CopyCheckCodes.SynonymChanged] = "시노님이 가리키는 테이블 바뀜",
        ["TargetMissing"] = "대상 테이블 없음",
        ["TargetNoWrite"] = "대상 쓰기 권한 없음",
        ["TargetOnlyConstraint"] = "대상에만 있는 제약",
        ["TargetProduction"] = "운영 대상",
        ["TargetRequiredColumnMissing"] = "필수 열 값 없음",
        ["TargetTriggers"] = "대상 트리거",
        ["UnsupportedType"] = "지원하지 않는 형식",
        ["WrongLengthDates"] = "날짜 길이 다름",
        [CopyCheckCodes.ColumnDropped] = "형식 때문에 뺀 열",
        [CopyCheckCodes.KeyColumnDropped] = "옮길 수 없는 키 열",
        [CopyCheckCodes.TypeConverted] = "형식 바꿔 옮김",
        [CopyCheckCodes.CrossCharset] = "대상 문자셋 안내",
        [CopyCheckCodes.BlobEmptyToNull] = "빈 BLOB 은 NULL",
        [CopyCheckCodes.CrossStringBytes] = "Oracle 바이트 한도 넘을 수 있음",
        [CopyCheckCodes.CharPadDiffers] = "CHAR 뒤 공백 달라짐",
        [CopyCheckCodes.SequenceDefaultDropped] = "시퀀스 기본값 뺌",
        [CopyCheckCodes.ConcurrentCopy] = "동시 복사 안내",
        [CopyCheckCodes.ReadPoint] = "시작 시점으로 읽기",
        [CopyCheckCodes.FlashbackNoPrivilege] = "시점 읽기 권한 없음",
        [CopyCheckCodes.SequenceCreated] = "시퀀스 함께 만듦",
        [CopyCheckCodes.SequenceBehind] = "대상 시퀀스가 키보다 뒤",
        [CopyCheckCodes.CompanionObjects] = "함께 만드는 객체",
        [CopyCheckCodes.ExternalLoad] = "외부 도구로 적재",
        [CopyCheckCodes.ExternalLoadFallback] = "기본 방식으로 적재",
        [CopyCheckCodes.AddColumn] = "대상에 열 추가",
        [CopyCheckCodes.AddColumnBlocked] = "열 추가 막힘",
    };

    public CheckItemViewModel(CheckItem item, IReadOnlyList<CheckChoiceViewModel> choices, string? tableText = null)
    {
        Item = item;
        Choices = choices;
        TableText = tableText ?? item.Table ?? string.Empty;
        foreach (var choice in choices)
        {
            choice.Owner = this;
        }

        Fix = item.Fixes.Count > 0 ? new FixRowViewModel(this, item.Fixes) : null;
    }

    /// <summary>그 자리에서 고칠 수 있으면 처리 줄(PC1). 없으면 null.</summary>
    public FixRowViewModel? Fix { get; }

    public bool HasFix => Fix is not null;

    /// <summary>처리가 없을 때만 예전 선택지·시퀀스 연결 체크를 상세 칸에 보인다(처리 줄이 같은 일을 한다).</summary>
    public bool ShowsChoices => Fix is null;

    /// <summary>그리드 「처리」 칸: 고칠 수 있는 처리 글(대안은 「/」로 잇는다). 없으면 빈 글자.</summary>
    public string FixText => Fix is null ? string.Empty : string.Join(" / ", Fix.Options.Select(o => o.Title));

    /// <summary>점검 항목 코드 → 한국어 이름 표. 시험이 문구 표(영어)와 맞는지 본다.</summary>
    public static IReadOnlyDictionary<string, string> CodeNameTable => CodeNames;

    public CheckItem Item { get; }

    public CheckLevel Level => Item.Level;

    public string Message => Item.Message;

    /// <summary>규칙 키(<see cref="CopyOwners.Key(CopyJob, TableRule)"/>: 기본 원본 계정의 표는 이름만). 작업 전체 항목이면 null.</summary>
    public string? Table => Item.Table;

    /// <summary>그리드·상세 칸에 보이는 표 이름 <c>계정.표</c>(작업에서 규칙을 찾지 못하면 키 그대로).</summary>
    public string TableText { get; }

    /// <summary>점검 항목 코드(Oracle 점검이 정한 이름). 그리드에는 <see cref="CodeText"/> 를 보이고 코드는 상세 칸에 작게 남긴다.</summary>
    public string Code => Item.Code;

    /// <summary>점검 항목의 사람이 읽는 이름(그리드 「항목」 칸). 모르는 코드면 코드 그대로. 영어 화면은 문구 표가 바꾼다.</summary>
    public string CodeText => CodeNames.TryGetValue(Item.Code, out var name) ? name : Item.Code;

    public IReadOnlyList<CheckChoiceViewModel> Choices { get; }

    /// <summary>시퀀스 후보 항목이면 「연결」 체크 한 개. 아니면 null.</summary>
    public SequenceLinkViewModel? SequenceLink { get; internal set; }

    public bool HasSequenceLink => SequenceLink is not null;

    /// <summary>상세 칸에 「연결」 체크를 보이는지(처리 줄이 있으면 그것을 쓴다).</summary>
    public bool ShowsSequenceLink => SequenceLink is not null && Fix is null;

    /// <summary>수준별 아이콘 키(오류 = 빨강, 확인 필요 = 주황·노랑, 통과 = 초록 계열 색은 아이콘 톤이 정한다).</summary>
    public string IconKey => Level switch
    {
        CheckLevel.Error => "error",
        CheckLevel.Confirm => "warn",
        _ => "ok",
    };

    public bool IsError => Level == CheckLevel.Error;

    public bool IsConfirm => Level == CheckLevel.Confirm;

    public bool IsPass => Level == CheckLevel.Pass;

    public string LevelText => Level switch
    {
        CheckLevel.Pass => "통과",
        CheckLevel.Confirm => "확인 필요",
        _ => "오류",
    };
}
