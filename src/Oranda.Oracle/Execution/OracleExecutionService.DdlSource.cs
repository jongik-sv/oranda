using Oracle.ManagedDataAccess.Client;
using Oranda.Core.Execution.Providers;

namespace Oranda.Oracle.Execution;

internal sealed partial class OracleExecutionService
{
    /// <summary>
    /// 같은 세션의 연결로 DBMS_METADATA·딕셔너리를 읽는다(<see cref="ChangeCapture"/> 의 Oracle 원천). 시간 제한은 토큰 취소(드라이버 Break)와 명령 제한 시간 둘 다 건다.
    /// </summary>
    internal sealed class OracleDdlSource(OracleConnection connection) : IDdlSource
    {
        /// <summary>ORA-31603: 객체가 없다.</summary>
        internal const int ObjectNotFound = 31603;

        /// <summary>객체는 있으나 DDL 을 읽을 수 없다(ORA-31603 + ALL_OBJECTS 에 있음). 실패 행으로 남긴다. 번호는 내부 표지로 ORA-01031 을 빌린다.</summary>
        internal const int InsufficientPrivileges = 1031;

        private const string DefaultOwner = "NVL(:owner, SYS_CONTEXT('USERENV', 'CURRENT_SCHEMA'))"; // ResolveTypeAsync 용

        public int ObjectNotFoundNumber => ObjectNotFound;

        public string DescribeError(int number, string? message) => $"ORA-{number:D5} {message}".TrimEnd();

        public async Task<string?> ResolveTypeAsync(string? owner, string name, CancellationToken ct)
        {
            try
            {
                await using var cmd = Command();
                cmd.CommandText = $"""
                    SELECT object_type FROM (
                      SELECT object_type FROM all_objects
                       WHERE owner = {DefaultOwner} AND object_name = :name
                         AND object_type IN ('TABLE', 'VIEW', 'SEQUENCE', 'SYNONYM', 'MATERIALIZED VIEW')
                       ORDER BY DECODE(object_type, 'MATERIALIZED VIEW', 0, 'TABLE', 1, 'VIEW', 2, 3))
                     WHERE ROWNUM = 1
                    """;
                Bind(cmd, owner, name);
                using (cmd.CancelOnToken(ct))
                {
                    return OracleValues.ToText(await cmd.ExecuteScalarAsync(ct));
                }
            }
            catch (OracleException)
            {
                return null;
            }
        }

        /// <summary>
        /// 핸들(<c>DBMS_METADATA.OPEN</c>)에 변환 설정을 직접 걸어 읽는다: 사용자가 DDL 보기에서 세션 변환(저장소·테이블스페이스 등)을
        /// 바꿔 두었어도 보관본이 달라지지 않는다(같으면 해시가 같아 중복이 쌓이지 않는다). 끝맺음(<c>SQLTERMINATOR</c>)은 켠다.
        /// DDL 이 없으면(ORA-31603 예외, 본문 없는 패키지는 NULL) ALL_OBJECTS 로 「객체 없음」과 「있으나 읽을 수 없음」을 가른다(실 DB 확인: 없는 표·SYS.DUAL 모두 ORA-31603).
        /// </summary>
        private const string ReadBlock = """
            DECLARE
              h NUMBER;
              th NUMBER;
              l_open BOOLEAN := TRUE;
              l_owner VARCHAR2(128) := NVL(:owner, SYS_CONTEXT('USERENV', 'CURRENT_SCHEMA'));
              l_ddl CLOB;
              l_exists NUMBER := 0;
              l_type VARCHAR2(40) := CASE :type WHEN 'PACKAGE_SPEC' THEN 'PACKAGE' WHEN 'TYPE_SPEC' THEN 'TYPE' ELSE REPLACE(:type, '_', ' ') END;
            BEGIN
              h := DBMS_METADATA.OPEN(:type);
              BEGIN
                DBMS_METADATA.SET_FILTER(h, 'SCHEMA', l_owner);
                DBMS_METADATA.SET_FILTER(h, 'NAME', :name);
                th := DBMS_METADATA.ADD_TRANSFORM(h, 'DDL');
                DBMS_METADATA.SET_TRANSFORM_PARAM(th, 'SQLTERMINATOR', TRUE);
                l_ddl := DBMS_METADATA.FETCH_CLOB(h);
              EXCEPTION
                WHEN OTHERS THEN
                  BEGIN
                    DBMS_METADATA.CLOSE(h);
                  EXCEPTION
                    WHEN OTHERS THEN NULL;
                  END;
                  l_open := FALSE;
                  -- 없는 객체(와 볼 수 없는 SYS 객체)는 NULL 이 아니라 ORA-31603 예외로 온다. 그 밖의 오류는 그대로 올린다.
                  IF SQLCODE <> -31603 THEN
                    RAISE;
                  END IF;
              END;
              IF l_open THEN
                DBMS_METADATA.CLOSE(h);
              END IF;
              IF l_ddl IS NULL AND :type <> 'DB_LINK' THEN
                SELECT COUNT(*) INTO l_exists FROM all_objects WHERE owner = l_owner AND object_name = :name AND object_type = l_type;
              END IF;
              :out_owner := l_owner;
              :out_exists := l_exists;
              :out_ddl := l_ddl;
            END;
            """;

        public async Task<DdlRead> ReadAsync(string getDdlType, string? owner, string name, CancellationToken ct)
        {
            try
            {
                await using var cmd = Command();
                cmd.CommandText = ReadBlock;
                cmd.Parameters.Add(new OracleParameter("owner", OracleDbType.Varchar2) { Value = (object?)owner ?? DBNull.Value });
                cmd.Parameters.Add(new OracleParameter("type", OracleDbType.Varchar2) { Value = getDdlType });
                cmd.Parameters.Add(new OracleParameter("name", OracleDbType.Varchar2) { Value = name });
                var outOwner = cmd.Parameters.Add("out_owner", OracleDbType.Varchar2, 128, null, System.Data.ParameterDirection.Output);
                var outExists = cmd.Parameters.Add("out_exists", OracleDbType.Int32, null, System.Data.ParameterDirection.Output);
                var outDdl = cmd.Parameters.Add("out_ddl", OracleDbType.Clob, null, System.Data.ParameterDirection.Output);
                using (cmd.CancelOnToken(ct))
                {
                    await cmd.ExecuteNonQueryAsync(ct);
                }

                var ownerText = OracleValues.ToText(outOwner.Value);
                var ddl = OracleValues.ToText(outDdl.Value);
                if (!string.IsNullOrEmpty(ddl))
                {
                    return new DdlRead(ddl, ownerText);
                }

                return OracleValues.ToInt(outExists.Value) > 0
                    ? new DdlRead(null, ownerText, InsufficientPrivileges, "ORA-31603: 객체는 있으나 DDL 을 읽을 수 없다(권한 부족 등)")
                    : new DdlRead(null, ownerText, ObjectNotFound, "ORA-31603: 객체를 찾지 못했다");
            }
            catch (OracleException ex)
            {
                return new DdlRead(null, null, ex.Number, FirstLine(ex.Message));
            }
        }

        private OracleCommand Command()
        {
            var cmd = connection.CreateCommand();
            cmd.BindByName = true;
            cmd.CommandTimeout = (int)ChangeCapture.Timeout.TotalSeconds;
            return cmd;
        }

        private static void Bind(OracleCommand cmd, string? owner, string name)
        {
            cmd.Parameters.Add(new OracleParameter("owner", OracleDbType.Varchar2) { Value = (object?)owner ?? DBNull.Value });
            cmd.Parameters.Add(new OracleParameter("name", OracleDbType.Varchar2) { Value = name });
        }

        private static string FirstLine(string message)
        {
            var line = message.Split('\n')[0].Trim();
            return line.Length <= 300 ? line : line[..300];
        }
    }
}
