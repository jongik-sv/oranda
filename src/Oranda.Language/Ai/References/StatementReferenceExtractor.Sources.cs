namespace Oranda.Language.Ai.References;

/// <summary>표 출처 읽기: FROM·JOIN·DML 대상의 표·인라인 뷰와 별칭.</summary>
public sealed partial class StatementReferenceExtractor
{
    private sealed partial class Parser
    {
        private void ParseTableSource(Block cur, bool columnListFollows = false)
        {
            if (Is(_i, "LATERAL") && Is(_i + 1, "("))
            {
                _i++;
            }

            if (Is(_i, "("))
            {
                if (IsQueryStart(_i + 1))
                {
                    _i++;
                    ParseQuery(cur, true);
                    if (Is(_i, ")"))
                    {
                        _i++;
                    }

                    var view = ReadAlias();
                    if (view is not null)
                    {
                        cur.Sources[view] = new Source(null);
                    }

                    return;
                }

                _uncertain = true; // 그 밖의 괄호(조인 묶음 등): 안의 객체를 찾지 못하므로 확신하지 않는다
                return;
            }

            if (Is(_i, "TABLE") && Is(_i + 1, "("))
            {
                _i++;
                _uncertain = true;
                CollectCalls();
                SkipGroup();
                var fn = ReadAlias();
                if (fn is not null)
                {
                    cur.Sources[fn] = new Source(null);
                }

                return;
            }

            if (_i >= _n || !t[_i].IsName)
            {
                _uncertain = true; // 이름이 아닌 것(예약어 이름의 표 등)이 FROM 자리에 왔다
                return;
            }

            var first = _i;
            var parts = new List<string> { t[_i].Name };
            _i++;
            while (_i + 1 < _n && t[_i].Upper == "." && t[_i + 1].IsName)
            {
                parts.Add(t[_i + 1].Name);
                _i += 2;
            }

            string? link = null;
            if (Is(_i, "@"))
            {
                _i++;
                if (_i < _n && t[_i].IsName)
                {
                    var sb = new System.Text.StringBuilder(t[_i].Name);
                    _i++;
                    while (_i + 1 < _n && t[_i].Upper == "." && t[_i + 1].IsName)
                    {
                        sb.Append('.').Append(t[_i + 1].Name);
                        _i += 2;
                    }

                    link = sb.ToString();
                }
            }

            if (Is(_i, "(") && !columnListFollows)
            {
                AddCall(parts, first);
                return; // FROM 안의 함수 호출(파이프라인 함수 등): 표가 아니다
            }

            var owner = parts.Count >= 2 ? parts[^2] : null;
            var name = parts[^1];
            var alias = ReadAlias();
            if (owner is null && link is null && IsCte(cur, name))
            {
                cur.Sources[alias ?? name] = new Source(null);
                return;
            }

            var obj = new ReferencedObject(owner, name, link);
            _objects.Add(obj);
            if (alias is not null)
            {
                cur.Sources[alias] = new Source(obj);
            }
            else
            {
                cur.Sources[name] = new Source(obj);
                if (owner is not null)
                {
                    cur.Sources[owner + "." + name] = new Source(obj);
                }
            }
        }

        private static bool IsCte(Block b, string name)
        {
            for (var x = b; x is not null; x = x.Parent)
            {
                if (x.Ctes.Contains(name))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>표 이름 뒤의 PARTITION(…)·SAMPLE 을 건너뛰고 별칭을 읽는다.</summary>
        private string? ReadAlias()
        {
            if (_i < _n && t[_i].Upper is "PARTITION" or "SUBPARTITION" && Is(_i + 1, "("))
            {
                _i++;
                SkipGroup();
            }

            if (Is(_i, "SAMPLE"))
            {
                _i++;
                if (Is(_i, "BLOCK"))
                {
                    _i++;
                }

                if (Is(_i, "("))
                {
                    SkipGroup();
                }

                if (Is(_i, "SEED") && Is(_i + 1, "("))
                {
                    _i++;
                    SkipGroup();
                }
            }

            if (Is(_i, "AS") && Is(_i + 1, "OF"))
            {
                _i += 2;
                if (_i < _n && t[_i].Upper is "SCN" or "TIMESTAMP" or "PERIOD")
                {
                    _i++;
                }

                if (Is(_i, "("))
                {
                    _uncertain |= IsQueryStart(_i + 1); // 시점 식 안의 부분 질의가 읽는 객체는 찾지 않는다
                    SkipGroup();
                }
                else if (_i < _n)
                {
                    _i++;
                }
            }

            if (Is(_i, "AS"))
            {
                _i++;
            }

            if (_i < _n && t[_i].IsName && !AliasStop.Contains(t[_i].Upper))
            {
                var alias = t[_i].Name;
                _i++;
                return alias;
            }

            return null;
        }
    }
}
