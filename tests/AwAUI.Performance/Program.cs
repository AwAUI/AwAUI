using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Diagnosers;
using BenchmarkDotNet.Jobs;
using BenchmarkDotNet.Running;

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
}

public static class Program
{
    public static void Main(string[] args) =>
        BenchmarkSwitcher.FromAssembly(typeof(Program).Assembly).Run(args, AbConfig.Create());
}
