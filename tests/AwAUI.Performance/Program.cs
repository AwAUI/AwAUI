using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Diagnosers;
using BenchmarkDotNet.Jobs;
using BenchmarkDotNet.Running;
#if NET11_0_OR_GREATER
using BenchmarkDotNet.Environments;
using BenchmarkDotNet.Toolchains;
using BenchmarkDotNet.Toolchains.CsProj;
using BenchmarkDotNet.Toolchains.DotNetCli;
using BenchmarkDotNet.Validators;
#endif

namespace AwAUI.Performance;

/// <summary>
/// 两个作业：Baseline 引用 AWAUI_BASELINE_SRC 指向的源码（优化前提交），Current 引用本仓库 src/。
/// 同一基准在两份源码上各跑一次，Ratio 列即为 Current / Baseline。
/// 未设置 AWAUI_BASELINE_SRC 时只跑 Current。
/// </summary>
public static class AbConfig
{
    public static IConfig Create()
    {
        // 以默认配置为底：保留控制台日志与 Markdown / CSV / HTML 导出
        var config = ManualConfig.Create(DefaultConfig.Instance);
        var job = Job.Default.WithWarmupCount(3).WithIterationCount(15);
#if NET11_0_OR_GREATER
        // BenchmarkDotNet 0.15.0 的 RuntimeMoniker 尚未收录 net11.0（NotRecognized 会在 BenchmarkRunnerClean 中抛异常）；
        // 用 Core10_0 绕过旧版枚举分支，而实际子进程构建与运行由 NetCoreAppSettings("net11.0") 驱动在 .NET 11.0 上执行。
        job = job.WithRuntime(CoreRuntime.Core10_0)
                 .WithToolchain(Net11Toolchain.Instance);
#endif
        var baseline = Environment.GetEnvironmentVariable("AWAUI_BASELINE_SRC");
        if (!string.IsNullOrEmpty(baseline))
        {
            config.AddJob(job.WithArguments(new[] { new MsBuildArgument($"/p:EngineSrc={baseline}") })
                             .WithId("Baseline").AsBaseline());
        }
        config.AddJob(job.WithId("Current"));
        config.AddDiagnoser(MemoryDiagnoser.Default);
        config.HideColumns("Error", "Median");
        return config;
    }

#if NET11_0_OR_GREATER
    sealed class Net11Toolchain : IToolchain
    {
        public static readonly IToolchain Instance = new Net11Toolchain(
            CsProjCoreToolchain.From(new NetCoreAppSettings("net11.0", null, ".NET 11.0")));

        readonly IToolchain _inner;
        Net11Toolchain(IToolchain inner) => _inner = inner;

        public string Name => _inner.Name;
        public IGenerator Generator => _inner.Generator;
        public IBuilder Builder => _inner.Builder;
        public IExecutor Executor => _inner.Executor;
        public bool IsInProcess => _inner.IsInProcess;
        public IEnumerable<ValidationError> Validate(BenchmarkCase benchmarkCase, BenchmarkDotNet.Characteristics.IResolver resolver) => [];
        public override string ToString() => _inner.ToString() ?? Name;
    }
#endif
}

public static class Program
{
    public static void Main(string[] args)
    {
#if AWAUI_CHART_FRAMES
        if (args is ["--chart-frames", var threads, ..] && args.Length <= 4)
        {
            var culture = System.Globalization.CultureInfo.InvariantCulture;
            ChartFrameProbe.Run(int.Parse(threads, culture), args.Length >= 3 ? int.Parse(args[2], culture) : 0,
                args.Length == 4 ? args[3] : null);
            return;
        }
#endif
        BenchmarkSwitcher.FromAssembly(typeof(Program).Assembly).Run(args, AbConfig.Create());
    }
}
