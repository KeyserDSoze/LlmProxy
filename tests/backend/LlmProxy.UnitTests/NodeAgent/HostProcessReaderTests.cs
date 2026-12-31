using LlmProxy.NodeAgent;

namespace LlmProxy.UnitTests.NodeAgent;

public sealed class HostProcessReaderTests
{
    private static readonly string ContainerId = new('a', 64);

    private static string Proc(params (int Pid, string Name, long Anon, long File, string Cgroup)[] processes)
    {
        var root = Directory.CreateTempSubdirectory("llmproxy-proc").FullName;
        Directory.CreateDirectory(Path.Combine(root, "sys"));
        foreach (var process in processes)
        {
            var directory = Directory.CreateDirectory(Path.Combine(root, process.Pid.ToString())).FullName;
            File.WriteAllText(Path.Combine(directory, "status"),
                $"Name:\t{process.Name}\nVmRSS:\t{process.Anon + process.File} kB\nRssAnon:\t  {process.Anon} kB\nRssFile:\t{process.File} kB\nRssShmem:\t0 kB\n");
            File.WriteAllText(Path.Combine(directory, "cgroup"), process.Cgroup + "\n");
        }
        return root;
    }

    [Fact]
    public void Memory_goes_to_the_container_or_the_systemd_unit_and_file_cache_is_not_counted()
    {
        var root = Proc(
            (10, "llama-server", 2 * 1024 * 1024, 40 * 1024 * 1024, "0::/system.slice/docker-" + ContainerId + ".scope"),
            (11, "ollama", 3 * 1024 * 1024, 0, "0::/system.slice/ollama.service"),
            (12, "kworker", 0, 0, "0::/"));
        try
        {
            var processes = HostProcessReader.Read(root);
            var names = HostProcessReader.ParseContainerIds(ContainerId + " llmproxy-chat-1\n");
            var result = HostProcessReader.Attribute(processes, names,
                [new ResourceContainer("llmproxy-chat-1", "chat-1", "org/chat", "llama.cpp", 2)],
                [new HostGpuProcess(0, 10, "llama-server", "C", 27), new HostGpuProcess(0, 11, "ollama", "C", 8),
                 new HostGpuProcess(0, 99, "gone", "C", 1)]);

            var container = Assert.Single(result.Containers);
            Assert.Equal(2, container.ProcessMemoryGiB);
            Assert.Equal(27, container.GpuMemoryGiB);
            var outside = Assert.Single(result.HostProcesses!);
            Assert.Equal("ollama", outside.Name);
            Assert.Equal("ollama.service", outside.Unit);
            Assert.Equal(3, result.HostProcessMemoryGiB);
            Assert.Equal(["llmproxy-chat-1", null, null], result.GpuProcesses.Select(process => process.ContainerName));
            Assert.Equal("ollama.service", result.GpuProcesses[1].Unit);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void A_missing_proc_directory_yields_nothing() =>
        Assert.Empty(HostProcessReader.Read("/nonexistent-proc-root"));
}
