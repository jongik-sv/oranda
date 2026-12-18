using Oranda.Core.Metadata;

namespace Oranda.Core.Schema.TableEdit;

public static partial class TableEditCheckPlanner
{
    // 검사 계획 세우기 중 저장 속성(설계 18.2)·LOB 저장·특수 표 판정.
    private sealed partial class Planner
    {
        // ---------- 저장(설계 18.2) ----------

        private bool Supports(TableEditFeature feature) => ReasonKey(feature) is null;

        /// <summary>방언 판정, 없으면 Core 보수 판정(<see cref="TableEditDefaults.StorageReasonKey"/>, 저장 페이지 기능만).</summary>
        private string? ReasonKey(TableEditFeature feature) =>
            dialect.UnsupportedReasonKey(feature, options.Server) ?? TableEditDefaults.StorageReasonKey(feature, options.Server);

        /// <summary>저장 칸 값 범위(PCTFREE 0~99, INITRANS 1~255, 병렬 0 이상)와 고급 압축 지원.</summary>
        private void StorageValues(TableStorage s, StorageChange which)
        {
            if (which.HasFlag(StorageChange.PctFree) && s.PctFree is < 0 or > 99)
            {
                Invalid(TableDraft.TableRowKey, "PCTFREE", "pctFreeRange");
            }

            if (which.HasFlag(StorageChange.InitTrans) && s.InitTrans is < 1 or > 255)
            {
                Invalid(TableDraft.TableRowKey, "INITRANS", "initTransRange");
            }

            if (which.HasFlag(StorageChange.Parallel) && s.Parallel is < 0)
            {
                Invalid(TableDraft.TableRowKey, "PARALLEL", "parallelRange");
            }

            if (which.HasFlag(StorageChange.Compression))
            {
                if (s.Compression == TableCompression.Advanced)
                {
                    Unsupported(TableEditFeature.AdvancedRowCompression, TableDraft.TableRowKey, edited.Name);
                }
                else if (s.Compression == TableCompression.Basic)
                {
                    Unsupported(TableEditFeature.BasicTableCompression, TableDraft.TableRowKey, edited.Name);
                }
                else if (s.Compression == TableCompression.Other)
                {
                    Invalid(TableDraft.TableRowKey, edited.Name, "compressionOther");
                }
            }
        }

        /// <summary>
        /// LOB 저장 절: LOB 형식이 아닌 열 ✖, 지원, 방식 낱말·SECUREFILE 전용 옵션(압축·중복 제거 — 방식을 못 쓰는 방언은 막음, Tibero 실측 밖), BASICFILE 에 그 옵션 ✖.
        /// </summary>
        private void LobValues(ColumnDraft c, LobStorage? current)
        {
            var target = c.Lob!;
            if (!TableEditDefaults.IsLobType(c.DataType) && current is null)
            {
                Invalid(c.RowKey, c.Name, "lobOnNonLob");
                return;
            }

            Unsupported(TableEditFeature.LobStorage, c.RowKey, c.Name);
            var secureFileOnly = (target.Compression is { } tc && tc != current?.Compression) || (target.Deduplicate is { } td && td != current?.Deduplicate);
            if ((target.Kind is { } kind && kind != current?.Kind) || secureFileOnly)
            {
                Unsupported(TableEditFeature.SecureFileLob, c.RowKey, c.Name);
            }

            // 편집 모델은 지금 값을 그대로 지니므로 바꾼 값만 본다(BASICFILE 로 바꾸면 문장은 지금 압축·중복 제거를 이어 쓰지 않는다).
            var basicFile = (target.Kind ?? current?.Kind) == LobStorageKind.BasicFile;
            var compressionSet = target.Compression is { } and not LobCompression.None && target.Compression != current?.Compression;
            var deduplicateSet = target.Deduplicate == true && current?.Deduplicate != true;
            if (basicFile && (compressionSet || deduplicateSet))
            {
                Invalid(c.RowKey, c.Name, "basicFileLobOption");
            }
        }

        /// <summary>새 테이블 저장 절(설계 18.2): 지원·값 범위·STORAGE 크기 글. GTT 는 저장 절을 쓰지 않으므로 ⚠. IOT 압축은 키 압축이라 ✖.</summary>
        private void NewStorage(IReadOnlyList<ColumnDraft> columns)
        {
            var empty = new TableDraft(edited.Owner, edited.Name);
            var which = TableDraftDiff.StorageChanges(empty, edited) & ~StorageChange.Tablespace;
            var lobs = columns.Where(c => TableDraftDiff.LobChanged(null, c.Lob)).ToList();
            if (which == StorageChange.None && lobs.Count == 0)
            {
                return;
            }

            if (edited.Kind == TableKind.Temporary)
            {
                Findings.Add(new CheckFinding(CheckSeverity.Warning, CheckCode.SettingIgnored, TableDraft.TableRowKey) { Subject = edited.Name, Detail = "temporaryStorage" });
                return;
            }

            if (which != StorageChange.None)
            {
                Unsupported(TableEditFeature.StorageAttributes, TableDraft.TableRowKey, edited.Name);
                StorageValues(edited.Storage, which);
                if (which.HasFlag(StorageChange.Compression) && edited.Kind == TableKind.Iot)
                {
                    Invalid(TableDraft.TableRowKey, edited.Name, "iotCompression");
                }

                foreach (var size in (string?[])[edited.Storage.InitialExtent, edited.Storage.NextExtent])
                {
                    if (!string.IsNullOrWhiteSpace(size) && !ExtentSize().IsMatch(size.Trim()))
                    {
                        Invalid(TableDraft.TableRowKey, size.Trim(), "extentSize");
                    }
                }
            }

            foreach (var c in lobs)
            {
                LobValues(c, null);
            }
        }

        /// <summary>기존 테이블에 더하는 열의 LOB 저장 절(GTT 는 쓰지 않으므로 ⚠).</summary>
        private void AddedLob(ColumnDraft c)
        {
            if (!TableDraftDiff.LobChanged(null, c.Lob))
            {
                return;
            }

            if (original.Kind == TableKind.Temporary)
            {
                Findings.Add(new CheckFinding(CheckSeverity.Warning, CheckCode.SettingIgnored, c.RowKey) { Subject = c.Name, Detail = "temporaryStorage" });
                return;
            }

            LobValues(c, null);
        }

        /// <summary>기존 테이블 저장 변경(설계 18.2). MOVE 가 생기면 참: 행 수 ⚠, ONLINE 이 안 되면 잠금 ⚠, 파티션 테이블 MOVE ✖.</summary>
        private bool AlterStorage(TableDraftChanges changes)
        {
            var lobs = changes.Columns.Where(d => d.State == DraftRowState.Modified && d.Changes.HasFlag(ColumnChange.Lob) && !TableDraftDiff.IsRecreated(d, dialect)).ToList();
            var table = changes.Storage & ~StorageChange.Extents;
            if (changes.Storage.HasFlag(StorageChange.Extents))
            {
                // TE-39: 기존 테이블의 STORAGE(INITIAL/NEXT)는 문장을 만들지 않는다.
                Findings.Add(new CheckFinding(CheckSeverity.Warning, CheckCode.SettingIgnored, TableDraft.TableRowKey) { Subject = original.Name, Detail = "existingStorage" });
            }

            if (table != StorageChange.None)
            {
                Unsupported(TableEditFeature.StorageAttributes, TableDraft.TableRowKey, edited.Name);
                StorageValues(edited.Storage, table);
            }

            foreach (var d in lobs)
            {
                LobValues(d.Edited!, d.Original!.Lob);
            }

            // 문장 빌더와 같은 규칙: Tibero 는 압축을 MOVE 없이 ALTER 로 바꾼다(TableEditDefaults.MoveCarriesAttributes).
            var moving = TableEditDefaults.MoveCarriesAttributes(dialect.Dbms) ? StorageChange.Tablespace | StorageChange.Compression : StorageChange.Tablespace;
            var moves = (table & moving) != 0 || lobs.Count > 0;
            if (!moves)
            {
                return false;
            }

            if (edited.Columns.FirstOrDefault(c => !c.IsDropped && c.DataType?.Trim().ToUpperInvariant() is "LONG" or "LONG RAW") is { } longColumn)
            {
                // LONG·LONG RAW 열이 있는 테이블은 MOVE 가 안 된다(ORA-00997).
                Invalid(TableDraft.TableRowKey, longColumn.Name, "longColumnMove");
            }

            if (original.IsPartitioned)
            {
                // 파티션 테이블은 테이블 단위 MOVE 가 안 된다(ORA-14511) — 파티션 페이지(18.4)에서.
                Invalid(TableDraft.TableRowKey, original.Name, "partitionedMove");
            }

            Checks.Add(new TableEditCheck(TableEditCheckKind.TableRewrite, CheckCode.TableRewrite, TableDraft.TableRowKey, original.Name));
            if (!Supports(TableEditFeature.OnlineMove))
            {
                Findings.Add(new CheckFinding(CheckSeverity.Warning, CheckCode.MoveLocksDml, TableDraft.TableRowKey) { Subject = original.Name });
            }

            return true;
        }

        private void Invalid(string rowKey, string subject, string reason) =>
            Findings.Add(new CheckFinding(CheckSeverity.Block, CheckCode.InvalidDefinition, rowKey) { Subject = subject, Detail = reason });

        /// <summary>기존 특수 테이블에서 허용 밖의 편집을 ✖(설계 3장·18.10).</summary>
        private void SpecialTable(TableDraftChanges changes)
        {
            if (original.Kind == TableKind.Heap)
            {
                return;
            }

            var addDrop = original.Kind is TableKind.Temporary or TableKind.Iot;
            void Block(string rowKey, string subject) =>
                Findings.Add(new CheckFinding(CheckSeverity.Block, CheckCode.Unsupported, rowKey) { Subject = subject, Detail = SpecialTableReasonKey });

            foreach (var d in changes.Columns)
            {
                var allowed = d.State switch
                {
                    DraftRowState.Added or DraftRowState.Dropped => addDrop,
                    _ => (d.Changes & ~(ColumnChange.Comment | ColumnChange.Default)) == 0,
                };
                if (!allowed)
                {
                    Block(d.RowKey, (d.Edited ?? d.Original)!.Name);
                }
            }

            foreach (var d in changes.Constraints)
            {
                Block(d.RowKey, (d.Edited ?? d.Original)!.Name);
            }

            foreach (var d in changes.Indexes)
            {
                Block(d.RowKey, (d.Edited ?? d.Original)!.Name);
            }

            if (changes.Storage != StorageChange.None)
            {
                Block(TableDraft.TableRowKey, edited.Name);
            }

            // GTT·IOT 이름 바꾸기는 된다(실측). 외부·클러스터는 막는다.
            if (changes.Renamed && !addDrop)
            {
                Block(TableDraft.TableRowKey, edited.Name);
            }
        }
    }
}
