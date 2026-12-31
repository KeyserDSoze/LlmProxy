using LlmProxy.NodeAgent;
using Microsoft.Extensions.Configuration;

namespace LlmProxy.UnitTests.NodeAgent;

public sealed class HostWorkloadTests
{
    private const string Table = """
          sl  local_address rem_address   st tx_queue rx_queue tr tm->when retrnsmt   uid  timeout inode
           0: 00000000:1F90 00000000:0000 0A 00000000:00000000 00:00000000 00000000     0        0 111 1 0000000000000000 100 0 0 10 0
           1: 0100007F:1F92 00000000:0000 0A 00000000:00000000 00:00000000 00000000     0        0 222 1 0000000000000000 100 0 0 10 0
           2: 0200000A:0050 00000000:0000 01 00000000:00000000 00:00000000 00000000     0        0 333 1 0000000000000000 100 0 0 10 0
        """;

    [Fact]
    public void Listening_sockets_say_whether_the_network_can_reach_them()
    {
        var sockets = ListeningSockets.Parse(Table);
        Assert.Equal(new ListeningPort("0.0.0.0", 8080, true), sockets[111]);
        Assert.Equal(new ListeningPort("127.0.0.1", 8082, false), sockets[222]);
        Assert.False(sockets.ContainsKey(333));
        var v6 = ListeningSockets.Parse("header\n   0: 00000000000000000000000001000000:0016 00000000000000000000000000000000:0000 0A 0:0 00:0 0 0 0 444 1 x 100 0 0 10 0\n");
        Assert.Equal(new ListeningPort("::1", 22, false), v6[444]);
    }

    [Theory]
    [InlineData("llmproxy-node-agent.service", true)]
    [InlineData("ssh.service", true)]
    [InlineData("docker.service", true)]
    [InlineData("NetworkManager.service", true)]
    [InlineData("systemd-resolved.service", true)]
    [InlineData("user@1000.service", true)]
    [InlineData("nvidia-persistenced.service", true)]
    [InlineData("llmproxy-llama.service", false)]
    [InlineData("llmproxy-laya.service", false)]
    [InlineData("ollama.service", false)]
    public void What_keeps_the_server_reachable_is_protected(string unit, bool protectedUnit) =>
        Assert.Equal(protectedUnit, HostWorkloadProtection.ForUnit(unit) is not null);

    [Fact]
    public async Task A_service_can_be_stopped_disabled_and_brought_back_but_a_protected_one_cannot()
    {
        if (!OperatingSystem.IsLinux()) return;
        var root = Directory.CreateTempSubdirectory("llmproxy-workloads").FullName;
        var token = TestContext.Current.CancellationToken;
        try
        {
            var proc = Path.Combine(root, "proc");
            Directory.CreateDirectory(Path.Combine(proc, "net"));
            File.WriteAllText(Path.Combine(proc, "net", "tcp"), Table);
            void Process(int pid, string name, long kib, string cgroup, params long[] sockets)
            {
                var directory = Directory.CreateDirectory(Path.Combine(proc, pid.ToString())).FullName;
                File.WriteAllText(Path.Combine(directory, "status"), $"Name:\t{name}\nUid:\t0\t0\t0\t0\nRssAnon:\t{kib} kB\n");
                File.WriteAllText(Path.Combine(directory, "cgroup"), cgroup + "\n");
                File.WriteAllText(Path.Combine(directory, "stat"), $"{pid} ({name}) S " + string.Join(' ', Enumerable.Repeat("0", 18)) + " 5000 0");
                var fd = Directory.CreateDirectory(Path.Combine(directory, "fd")).FullName;
                for (var i = 0; i < sockets.Length; i++) File.CreateSymbolicLink(Path.Combine(fd, i.ToString()), $"socket:[{sockets[i]}]");
            }
            Process(10, "llama-server", 2 * 1024 * 1024, "0::/system.slice/llmproxy-llama.service", 111);
            Process(20, "sshd", 1024, "0::/system.slice/ssh.service", 555);
            File.AppendAllText(Path.Combine(proc, "net", "tcp"), "\n   3: 00000000:0016 00000000:0000 0A 0:0 00:0 0 0 0 555 1 x 100 0 0 10 0\n");
            Process(30, "python3", 3 * 1024 * 1024, "0::/user.slice/user-0.slice/session-3.scope");

            var log = Path.Combine(root, "calls.log");
            string Script(string name, string body)
            {
                var path = Path.Combine(root, name);
                File.WriteAllText(path, $"#!/bin/sh\necho \"{name} $*\" >> '{log}'\n{body}\n");
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                return path;
            }
            var systemctl = Script("systemctl", "[ \"$1\" = is-enabled ] && echo enabled\nexit 0");
            var docker = Script("docker", "exit 0");
            var options = NodeAgentOptions.From(new ConfigurationBuilder().Build()) with { DataDirectory = root, DockerExecutable = docker };
            var registry = new ManagedModelRegistry(options);
            var runner = new ProcessRunner();
            var diagnostics = new NodeResourceDiagnostics(options, runner, registry, new GpuRuntimeSafety(options, runner));
            var service = new HostWorkloadService(options, runner, registry, diagnostics) { ProcRoot = proc, SystemctlExecutable = systemctl };

            var listed = (await service.ListAsync(token)).Workloads;
            var llama = listed.Single(item => item.Name == "llmproxy-llama.service");
            Assert.Equal(("service:llmproxy-llama.service", "service", 2d, true), (llama.Key, llama.Kind, llama.MemoryGiB, llama.StartsAtBoot));
            Assert.Null(llama.Protected);
            Assert.True(Assert.Single(llama.Ports).Network);
            // Little memory, but it listens on the network, so it is shown, and it cannot be stopped.
            var sshd = listed.Single(item => item.Name == "ssh.service");
            Assert.NotNull(sshd.Protected);
            Assert.Equal("process:30:5000", listed.Single(item => item.Kind == "process").Key);

            await Assert.ThrowsAsync<KeyNotFoundException>(() => service.StopAsync("service:anything.service", true, token));
            await Assert.ThrowsAsync<InvalidOperationException>(() => service.StopAsync(sshd.Key, true, token));

            var result = await service.StopAsync(llama.Key, true, token);
            Assert.Contains("will not start at boot", result.Message);
            var calls = await File.ReadAllTextAsync(log, token);
            Assert.Contains("systemctl stop llmproxy-llama.service", calls);
            Assert.Contains("systemctl disable llmproxy-llama.service", calls);

            Directory.Delete(Path.Combine(proc, "10"), true);
            var stopped = Assert.Single((await service.ListAsync(token)).Stopped);
            Assert.True(stopped.DisabledAtBoot);

            await service.RestoreAsync(stopped.Key, token);
            calls = await File.ReadAllTextAsync(log, token);
            Assert.Contains("systemctl enable llmproxy-llama.service", calls);
            Assert.Contains("systemctl start llmproxy-llama.service", calls);
            Assert.Empty((await service.ListAsync(token)).Stopped);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task Someone_elses_container_can_be_stopped_and_gets_its_restart_policy_back_but_a_managed_one_is_not_listed()
    {
        if (!OperatingSystem.IsLinux()) return;
        var root = Directory.CreateTempSubdirectory("llmproxy-workloads").FullName;
        var token = TestContext.Current.CancellationToken;
        try
        {
            var log = Path.Combine(root, "calls.log");
            var docker = Path.Combine(root, "docker");
            var stopped = Path.Combine(root, "stopped");
            var mine = new string('a', 64);
            var other = new string('b', 64);
            File.WriteAllText(docker, $$"""
                #!/bin/sh
                echo "docker $*" >> '{{log}}'
                if [ "$1" = ps ]; then echo "{{mine}} llmproxy-chat-1"; [ -f '{{stopped}}' ] || echo "{{other}} webui"; exit 0; fi
                if [ "$1" = inspect ]; then printf '/webui\ttrue\tunless-stopped\t%s\n' '{"80/tcp":[{"HostIp":"0.0.0.0","HostPort":"3000"}]}'; exit 0; fi
                [ "$1" = stop ] && touch '{{stopped}}'
                exit 0
                """);
            File.SetUnixFileMode(docker, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Directory.CreateDirectory(Path.Combine(root, "proc"));
            var options = NodeAgentOptions.From(new ConfigurationBuilder().Build()) with { DataDirectory = root, DockerExecutable = docker };
            var registry = new ManagedModelRegistry(options);
            await registry.UpsertAsync(new ManagedModelRecord { InstallationId = "chat-1", Runtime = "llama.cpp", CatalogModelId = "custom",
                ProviderModelName = "org/model", Port = 18000, TensorParallelSize = 1 }, token);
            var runner = new ProcessRunner();
            var service = new HostWorkloadService(options, runner, registry,
                new NodeResourceDiagnostics(options, runner, registry, new GpuRuntimeSafety(options, runner))) { ProcRoot = Path.Combine(root, "proc") };

            var web = Assert.Single((await service.ListAsync(token)).Workloads);
            Assert.Equal(("container:webui", "container", true, 3000), (web.Key, web.Kind, web.StartsAtBoot, Assert.Single(web.Ports).Port));

            await service.StopAsync(web.Key, true, token);
            var entry = Assert.Single((await service.ListAsync(token)).Stopped);
            await service.RestoreAsync(entry.Key, token);

            var calls = await File.ReadAllTextAsync(log, token);
            Assert.Contains("docker stop webui", calls);
            Assert.Contains("docker update --restart=no webui", calls);
            Assert.Contains("docker update --restart=unless-stopped webui", calls);
            Assert.Contains("docker start webui", calls);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void A_gateway_installed_on_the_same_host_is_out_of_reach()
    {
        Assert.NotNull(HostWorkloadProtection.ForContainer("llmproxy-full-postgres-1", "llmproxy-full"));
        Assert.NotNull(HostWorkloadProtection.ForContainer("edge-cloudflared-1"));
        Assert.Null(HostWorkloadProtection.ForContainer("vuxo-postgres-1", "vuxo"));
    }

    [Fact]
    public void Published_container_ports_are_read_from_docker()
    {
        var ports = HostWorkloadService.PublishedPorts("""{"80/tcp":[{"HostIp":"0.0.0.0","HostPort":"8081"}],"90/tcp":[{"HostIp":"127.0.0.1","HostPort":"9000"}],"99/tcp":null}""");
        Assert.Equal([new ListeningPort("0.0.0.0", 8081, true), new ListeningPort("127.0.0.1", 9000, false)], ports);
        Assert.Empty(HostWorkloadService.PublishedPorts("null"));
    }
}
