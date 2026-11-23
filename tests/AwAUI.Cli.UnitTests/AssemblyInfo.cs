using Xunit;

// 打包测试会调用 dotnet pack 并写 obj/bin：不并发运行，避免多个测试同时操作同一目录。
[assembly: CollectionBehavior(DisableTestParallelization = true)]
