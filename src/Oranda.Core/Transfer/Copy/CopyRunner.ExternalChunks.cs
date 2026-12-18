using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using System.Runtime.Versioning;
using Oranda.Core.Transfer.Copy.ExternalLoad;

namespace Oranda.Core.Transfer.Copy;

/// <summary>
/// 외부 적재 도구의 조각(<see cref="ExternalChunk"/>)과 조각 흐름(<see cref="ChunkPipe"/>): 데이터 파일·파이프 쓰기, 제어 파일, 도구 실행, 로그·bad 읽기.
/// </summary>
public partial class CopyRunner
{
    /// <summary>
    /// 조각 하나: 작업 폴더와 그 데이터 파일 쓰기(레코드 번호는 조각 안에서 1부터 — 거절 행 키는 그 조각의 키 파일에서 찾는다).
    /// <see cref="Pipe"/> 가 있으면 데이터는 파일이 아니라 그 파이프로 간다(결정 98).
    /// </summary>
    private sealed class ExternalChunk(int index, LoaderWorkspace workspace, LoaderDataWriter writer, NamedPipeServerStream? pipe = null) : IDisposable
    {
        public int Index { get; } = index;

        public LoaderWorkspace Workspace { get; } = workspace;

        public LoaderDataWriter Writer { get; } = writer;

        public NamedPipeServerStream? Pipe { get; } = pipe;

        public void Dispose()
        {
            if (Pipe is null)
            {
                Writer.Dispose();
            }
            else
            {
                // 파이프: 도구가 먼저 끝났거나 연결 전이면 비우기가 실패한다(남은 데이터는 버린다).
                try
                {
                    Writer.Dispose();
                }
                catch (Exception ex) when (ex is IOException or InvalidOperationException or ObjectDisposedException)
                {
                }

                Pipe.Dispose();
            }

            Workspace.Dispose();
        }
    }

    /// <summary>조각 하나의 도구 실행 결과.</summary>
    private sealed record ChunkRun(ExternalProcessResult Result, LoaderLogResult Log, string? LogText);

    /// <summary>
    /// 조각 파일 쓰기와 도구 실행 겹치기(결정 97). <see cref="HandAsync"/> = 다 쓴 조각을 넘긴다: 앞 조각의 도구가 끝나기를 기다려 판정한 뒤 이 조각의 도구를 띄우고 바로 돌아온다
    /// (부른 쪽은 다음 조각을 쓴다). <see cref="FinishAsync"/> = 마지막 도구를 기다려 판정. 실패 이유(문자열)를 돌려주면 부른 쪽이 멈춘다. <see cref="DrainAsync"/> = 정리(예외·취소 포함).
    /// <para>
    /// 파이프(<paramref name="streaming"/>, 결정 98): 조각은 하나뿐이다. <see cref="NewChunkAsync"/> 가 파이프를 만들고 도구를 띄운 뒤 도구가 파이프를 열 때까지 기다린다.
    /// 부른 쪽이 행을 쓰는 동안 도구가 읽고, <see cref="HandAsync"/> 가 도구가 다 읽기를 기다려 파이프를 닫고(도구는 파일 끝으로 본다) 도구 결과를 판정한다.
    /// 중간에 멈추면(<see cref="DrainAsync"/>) 도구를 먼저 끝낸다 — 파이프를 닫으면 도구가 받은 데까지 넣고 확정하기 때문이다.
    /// </para>
    /// </summary>
    private sealed class ChunkPipe(RunState run, CopyTablePlan plan, TableState table, RowShape shape, IReadOnlyList<LoaderColumn> columns,
                                   ExternalToolInfo tool, ExternalLoadLogin login, bool direct, bool streaming, int maxFailed, long? estimated, CancellationToken ct)
    {
        /// <summary>파이프 쓰기 버퍼(바이트).</summary>
        private const int PipeBufferBytes = 1 << 20;

        private readonly List<ExternalChunk> _open = [];
        private ExternalChunk? _pendingChunk;
        private Task<ChunkRun>? _pending;
        private CancellationTokenSource? _toolCts;
        private long _chunkStarted;

        public long Loaded { get; private set; }

        public long Records { get; private set; }

        public int Chunks { get; private set; }

        /// <summary>조각을 쓰는 데(원본 읽기 포함) 쓴 시간: 조각의 첫 행부터 다 쓸 때까지. 도구를 기다린 시간은 들지 않는다(파이프는 도구가 읽기를 기다린 시간이 든다).</summary>
        public long WriteTicks { get; private set; }

        /// <summary>도구가 돈 시간(조각 합).</summary>
        public long ToolTicks { get; private set; }

        private string Name => CopyLoad.ToolName(tool.Kind);

        /// <summary>새 조각. 파이프면 도구를 띄우고 파이프를 열 때까지 기다린다 — 그 전에 도구가 끝나면 (null, 실패 이유).</summary>
        public async Task<(ExternalChunk? Chunk, string? Problem)> NewChunkAsync()
        {
            Chunks++;
            var workspace = LoaderWorkspace.Create(run.External!.WorkRoot, run.RunId, table.Name);
            var format = ExternalLoadControl.FileFormat(tool.Kind);
            if (!streaming)
            {
                var chunk = new ExternalChunk(Chunks, workspace, new LoaderDataWriter(workspace.Directory, columns, format));
                _open.Add(chunk);
                _chunkStarted = Stopwatch.GetTimestamp();
                return (chunk, null);
            }

            ExternalChunk piped;
            NamedPipeServerStream? server = null;
            try
            {
                // 현재 사용자만 열 수 있는 파이프(다른 사용자가 먼저 붙어 데이터를 읽지 못하게). 이름은 실행마다 새로.
                var pipeName = $"oranda-load-{Environment.ProcessId.ToString(CultureInfo.InvariantCulture)}-{Guid.NewGuid():N}";
                server = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                                                   PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, 0, PipeBufferBytes);
                piped = new ExternalChunk(Chunks, workspace, new LoaderDataWriter(workspace.Directory, columns, format, server, PipePath(pipeName)), server);
            }
            catch
            {
                server?.Dispose();
                workspace.Dispose();
                throw;
            }

            _open.Add(piped);
            _chunkStarted = Stopwatch.GetTimestamp();
            if (Start(piped) is { } problem)
            {
                return (null, problem);
            }

            using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var connect = piped.Pipe!.WaitForConnectionAsync(stop.Token);
            if (await Task.WhenAny(connect, _pending!) != connect)
            {
                await stop.CancelAsync();
                try
                {
                    await connect;
                }
                catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException)
                {
                }

                ct.ThrowIfCancellationRequested();
                return (null, await JudgePendingAsync() ?? $"{Name} 이(가) 데이터 파이프를 열지 않고 끝났습니다");
            }

            await connect;
            return (piped, null);
        }

        public async Task<string?> HandAsync(ExternalChunk chunk)
        {
            if (streaming)
            {
                // 도구가 다 읽기를 기다려 파이프를 닫는다(도구는 파일 끝으로 본다). 그 뒤 도구가 끝나기를 기다려 판정.
                string? broken = null;
                try
                {
                    chunk.Writer.Flush();
                    if (OperatingSystem.IsWindows())
                    {
                        WaitForDrain(chunk.Pipe!);
                    }

                    chunk.Writer.Complete();
                }
                catch (IOException ex)
                {
                    broken = SafeError(ex.Message);
                }

                WriteTicks += Stopwatch.GetTimestamp() - _chunkStarted;
                Records += chunk.Writer.Records;
                return await JudgePendingAsync() ?? (broken is null ? null : $"{Name} 이(가) 데이터를 다 읽기 전에 파이프를 닫았습니다: {broken}");
            }

            chunk.Writer.Complete();
            WriteTicks += Stopwatch.GetTimestamp() - _chunkStarted;
            Records += chunk.Writer.Records;
            if (await JudgePendingAsync() is { } problem)
            {
                return problem;
            }

            return Start(chunk);
        }

        /// <summary>파이프에 쓰다 끊겼다(도구가 먼저 닫았다): 쓰기를 접고 도구 결과로 판정한다.</summary>
        public async Task<string> BrokenAsync(ExternalChunk chunk, IOException ex)
        {
            try
            {
                chunk.Writer.Complete();
            }
            catch (Exception e) when (e is IOException or InvalidOperationException or ObjectDisposedException)
            {
            }

            WriteTicks += Stopwatch.GetTimestamp() - _chunkStarted;
            Records += chunk.Writer.Records;
            return await JudgePendingAsync() ?? $"{Name} 이(가) 데이터를 다 읽기 전에 파이프를 닫았습니다: {SafeError(ex.Message)}";
        }

        public Task<string?> FinishAsync() => JudgePendingAsync();

        /// <summary>도는 도구를 기다리고(결과는 버린다) 남은 조각 폴더를 지운다. 파이프면 도구를 먼저 끝낸다(받은 데까지 확정하지 않게). 여러 번 불러도 된다.</summary>
        public async Task DrainAsync()
        {
            if (_pending is { } pending)
            {
                _pending = null;
                if (streaming && _toolCts is { } toolCts)
                {
                    await toolCts.CancelAsync(); // 실행기가 프로세스 트리를 끝낸다
                }

                try
                {
                    await pending;
                }
                catch (Exception ex) when (ex is OperationCanceledException or ExternalProcessException or IOException or UnauthorizedAccessException)
                {
                    // 이미 실패·취소로 나가는 길이다.
                }
            }

            foreach (var chunk in _open)
            {
                chunk.Dispose();
                if (chunk.Workspace.CleanupFailure is { } failure)
                {
                    run.Notices.Add($"{table.Name}: 외부 도구 임시 폴더를 지우지 못했습니다({failure}).");
                }
            }

            _open.Clear();
            _toolCts?.Dispose();
            _toolCts = null;
        }

        /// <summary>이름 있는 파이프의 Win32 경로.</summary>
        internal static string PipePath(string pipeName) => @"\\.\pipe\" + pipeName;

        [SupportedOSPlatform("windows")]
        private static void WaitForDrain(NamedPipeServerStream pipe) => pipe.WaitForPipeDrain();

        /// <summary>이 조각의 도구를 띄운다(기다리지 않음). 준비하지 못하면 실패 이유.</summary>
        private string? Start(ExternalChunk chunk)
        {
            // 남은 실패 행 한도 안에서 이 조각을 넘긴다.
            var errors = Math.Max(0, maxFailed - table.PendingFailed.Count);
            PreparedLoad prepared;
            try
            {
                prepared = ExternalLoadControl.Prepare(tool.Kind, chunk.Workspace, tool.Path!, TargetOwnerOf(plan), plan.Rule.Table, columns, chunk.Writer.DataFile,
                                                       errors, direct, login, run.External!.PasswordVia);
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
            {
                return $"{Name} 실행을 준비하지 못했습니다: {SafeError(ex.Message)}";
            }

            if (chunk.Index == 1)
            {
                run.Log($"{Name} 실행: {prepared.Description}", CopyLogKind.Statement);
            }

            if (!streaming)
            {
                run.Progress(table.Name, table.SourceRows, estimated, PhaseExternal);
            }

            _toolCts?.Dispose();
            _toolCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            _pendingChunk = chunk;
            _pending = RunToolAsync(chunk, prepared, _toolCts.Token);
            return null;
        }

        private async Task<ChunkRun> RunToolAsync(ExternalChunk chunk, PreparedLoad prepared, CancellationToken token)
        {
            var toolStarted = Stopwatch.GetTimestamp();
            ExternalProcessResult result;
            try
            {
                prepared.Begin(); // 비밀 parfile(조정 결정 89 차선)이면 여기서 쓴다
                result = await run.External!.Runner.RunAsync(prepared.Start, token);
            }
            finally
            {
                if (!prepared.End())
                {
                    run.Notices.Add($"{table.Name}: {Name} 의 임시 parfile 을 바로 지우지 못했습니다(작업 폴더 정리가 다시 지웁니다).");
                }

                ToolTicks += Stopwatch.GetTimestamp() - toolStarted;
            }

            // 로그 파일을 만들기 전에 멈췄으면(접속 실패 등) 표준 출력을 같은 규칙으로 읽는다.
            var logText = chunk.Workspace.ReadText(prepared.LogFile);
            return new ChunkRun(result, ExternalLoadControl.ParseLog(tool.Kind, logText ?? result.StandardOutput), logText);
        }

        /// <summary>앞 조각의 도구를 기다려 판정한다: 실패 이유 또는 null(넣은 수·거절 행을 반영하고 그 조각 폴더를 지운다).</summary>
        private async Task<string?> JudgePendingAsync()
        {
            if (_pending is not { } pending || _pendingChunk is not { } chunk)
            {
                return null;
            }

            ChunkRun done;
            try
            {
                done = await pending;
            }
            catch (Exception ex) when (ex is ExternalProcessException or IOException or UnauthorizedAccessException)
            {
                _pending = null;
                return $"{Name} 을(를) 실행하지 못했습니다: {SafeError(ex.Message)}";
            }
            _pending = null;
            _pendingChunk = null;
            var (result, log, logText) = done;
            run.Log($"{Name} 끝(조각 {chunk.Index.ToString(CultureInfo.InvariantCulture)}) · 종료 코드 {result.ExitCode.ToString(CultureInfo.InvariantCulture)}"
                    + $" · 넣음 {(log.Loaded is { } n ? n.ToString("N0", CultureInfo.InvariantCulture) : "모름")} · 거부 {log.Rejected.ToString("N0", CultureInfo.InvariantCulture)}");
            if (ToolSummary(logText) is { Length: > 0 } summary)
            {
                run.Log($"{Name} 로그 요약: {summary}"); // Path used·Bind array·Elapsed time 등(속도 확인용)
            }

            foreach (var fatal in log.Fatal.Take(5))
            {
                run.Log($"{Name}: {SafeError(fatal)}", CopyLogKind.Warning);
            }

            Loaded += log.Loaded ?? 0;
            var problem = ExternalProblem(tool.Kind, result, log, table.PendingFailed.Count, maxFailed);
            if (problem is not null)
            {
                // 원인을 볼 수 있게 도구의 표준 출력·오류와 로그 파일을 작업 로그에 남긴다(비밀번호는 가린다, 길면 자른다).
                run.Log($"{Name} 출력(실패 원인 확인용):\n" + ToolOutput(result, logText, login.Password), CopyLogKind.Warning);
                return problem;
            }

            var keys = chunk.Writer.ReadKeys(log.Rejects.Select(r => r.Record).ToHashSet());
            foreach (var reject in log.Rejects)
            {
                var key = keys.TryGetValue(reject.Record, out var texts) ? KeyOf(shape, texts) : new Dictionary<string, string?>(StringComparer.Ordinal);
                table.PendingFailed.Add(new FailedRow(table.Name, key, SafeError(reject.Error)));
            }

            chunk.Dispose();
            _open.Remove(chunk);
            return null;
        }
    }
}
