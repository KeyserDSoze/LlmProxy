using System.Globalization;
using System.Net;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LlmProxy.NodeAgent;

public sealed record ListeningPort(string Address, int Port, bool Network);

/// <summary>Something on the server that LlmProxy did not start. <c>Kind</c>: service, user-service, container or process.</summary>
public sealed record HostWorkload(string Key, string Kind, string Name, string? Programs, string? User, double MemoryGiB,
    bool? StartsAtBoot, IReadOnlyList<ListeningPort> Ports, string? Protected);

public sealed record StoppedWorkload(string Key, string Kind, string Name, string? User, bool DisabledAtBoot,
    string? RestartPolicy, DateTimeOffset StoppedAtUtc);

public sealed record HostWorkloadList(IReadOnlyList<HostWorkload> Workloads, IReadOnlyList<StoppedWorkload> Stopped);
public sealed record HostWorkloadStopRequest(string Key, bool DisableAtBoot = false);
public sealed record HostWorkloadRestoreRequest(string Key);
public sealed record HostWorkloadResult(string Message);

/// <summary>What must keep running: without these the server, the way to reach it or LlmProxy itself stops working.</summary>
public static class HostWorkloadProtection
{
    private const string LlmProxy = "Needed by LlmProxy.";
    private const string Access = "Needed to reach the server over the network.";
    private const string System = "Part of the operating system or desktop.";

    private static readonly Dictionary<string, string> Units = new(StringComparer.OrdinalIgnoreCase)
    {
        ["llmproxy.service"] = LlmProxy, ["llmproxy-node-agent.service"] = LlmProxy, ["llmproxy-update-agent.service"] = LlmProxy,
        ["docker.service"] = LlmProxy, ["docker.socket"] = LlmProxy, ["containerd.service"] = LlmProxy,
        ["ssh.service"] = Access, ["sshd.service"] = Access, ["NetworkManager.service"] = Access, ["networking.service"] = Access,
        ["wpa_supplicant.service"] = Access, ["tailscaled.service"] = Access, ["cloudflared.service"] = Access,
        ["avahi-daemon.service"] = Access, ["ufw.service"] = Access, ["firewalld.service"] = Access, ["iwd.service"] = Access,
        ["dbus.service"] = System, ["polkit.service"] = System, ["snapd.service"] = System, ["gdm.service"] = System,
        ["gdm3.service"] = System, ["display-manager.service"] = System, ["chrony.service"] = System, ["cron.service"] = System,
        ["rsyslog.service"] = System, ["accounts-daemon.service"] = System, ["udisks2.service"] = System, ["upower.service"] = System,
        ["thermald.service"] = System, ["irqbalance.service"] = System, ["power-profiles-daemon.service"] = System
    };

    private static readonly Dictionary<string, string> Programs = new(StringComparer.Ordinal)
    {
        ["systemd"] = System, ["sshd"] = Access, ["gnome-shell"] = System, ["gnome-session-b"] = System, ["Xorg"] = System,
        ["Xwayland"] = System, ["gdm-session-wor"] = System, ["dockerd"] = LlmProxy, ["containerd"] = LlmProxy,
        ["containerd-shim"] = LlmProxy, ["docker-proxy"] = LlmProxy, ["LlmProxy.NodeAg"] = LlmProxy, ["tailscaled"] = Access
    };

    public static string? ForUnit(string unit)
    {
        if (Units.TryGetValue(unit, out var reason)) return reason;
        if (unit.StartsWith("systemd-", StringComparison.OrdinalIgnoreCase) || unit.StartsWith("user@", StringComparison.OrdinalIgnoreCase) ||
            unit.StartsWith("getty@", StringComparison.OrdinalIgnoreCase) || unit.StartsWith("serial-getty@", StringComparison.OrdinalIgnoreCase))
            return System;
        return unit.StartsWith("nvidia-", StringComparison.OrdinalIgnoreCase) ? System : null;
    }

    public static string? ForProgram(string program) => Programs.GetValueOrDefault(program);

    /// <summary><paramref name="composeProject"/> keeps a gateway installed on the same host (and its database) out of reach.</summary>
    public static string? ForContainer(string name, string? composeProject = null) =>
        composeProject?.Contains("llmproxy", StringComparison.OrdinalIgnoreCase) == true ? LlmProxy
        : name.Contains("cloudflared", StringComparison.OrdinalIgnoreCase) || name.Contains("tailscale", StringComparison.OrdinalIgnoreCase)
            ? Access : null;
}

/// <summary>Listening TCP sockets from <c>/proc</c>, matched to the process that holds them.</summary>
public static class ListeningSockets
{
    /// <summary>Lines of <c>/proc/net/tcp</c> or <c>tcp6</c> in LISTEN state, as socket inode to address and port.</summary>
    public static IReadOnlyDictionary<long, ListeningPort> Parse(string table)
    {
        var result = new Dictionary<long, ListeningPort>();
        foreach (var line in table.Split('\n', StringSplitOptions.RemoveEmptyEntries).Skip(1))
        {
            var fields = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length < 10 || fields[3] != "0A") continue;
            var local = fields[1].Split(':');
            if (local.Length != 2 || local[0].Length is not (8 or 32) ||
                !int.TryParse(local[1], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var port) ||
                !long.TryParse(fields[9], NumberStyles.None, CultureInfo.InvariantCulture, out var inode)) continue;
            var bytes = Convert.FromHexString(local[0]);
            // The kernel prints each 32-bit word of the address in host (little-endian) order.
            for (var word = 0; word < bytes.Length; word += 4) Array.Reverse(bytes, word, 4);
            var address = new IPAddress(bytes);
            if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
            result[inode] = new ListeningPort(address.ToString(), port, !IPAddress.IsLoopback(address));
        }
        return result;
    }

    public static IReadOnlyDictionary<int, IReadOnlyList<ListeningPort>> ByProcess(IEnumerable<int> pids, string procRoot = "/proc")
    {
        var sockets = new Dictionary<long, ListeningPort>();
        foreach (var file in new[] { "net/tcp", "net/tcp6" })
        {
            try { foreach (var (inode, port) in Parse(File.ReadAllText(Path.Combine(procRoot, file)))) sockets[inode] = port; }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }

        var result = new Dictionary<int, IReadOnlyList<ListeningPort>>();
        foreach (var pid in pids)
        {
            var found = new List<ListeningPort>();
            try
            {
                foreach (var descriptor in new DirectoryInfo(Path.Combine(procRoot, pid.ToString(CultureInfo.InvariantCulture), "fd")).EnumerateFileSystemInfos())
                {
                    var target = descriptor.LinkTarget;
                    if (target is not null && target.StartsWith("socket:[", StringComparison.Ordinal) &&
                        long.TryParse(target[8..^1], NumberStyles.None, CultureInfo.InvariantCulture, out var inode) &&
                        sockets.TryGetValue(inode, out var port))
                        found.Add(port);
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            if (found.Count > 0) result[pid] = found;
        }
        return result;
    }
}

/// <summary>
/// Shows what else runs on the server and lets an administrator stop it, keep it from starting at boot and bring it back.
/// Only entries the Agent itself just listed can be stopped, and protected ones never are. Commands are run without a shell
/// and command lines of other processes are never read.
/// </summary>
public sealed partial class HostWorkloadService(NodeAgentOptions options, ProcessRunner runner, ManagedModelRegistry registry,
    NodeResourceDiagnostics diagnostics)
{
    private const double ListedMemoryGiB = 0.1;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly SemaphoreSlim _gate = new(1, 1);
    private string StatePath => Path.Combine(options.DataDirectory, "stopped-workloads.json");

    public string ProcRoot { get; init; } = "/proc";
    public string PasswdPath { get; init; } = "/etc/passwd";
    public string SystemctlExecutable { get; init; } = "systemctl";

    private sealed record Found(HostWorkload Workload, string? Unit, uint? Uid, int? Pid);
    private sealed record Container(string Name, bool Running, string RestartPolicy, IReadOnlyList<ListeningPort> Ports, string? ComposeProject);

    [DllImport("libc", EntryPoint = "kill", SetLastError = true)]
    private static extern int Kill(int pid, int signal);

    [GeneratedRegex(@"^[A-Za-z0-9_][A-Za-z0-9@_.:\\-]{0,250}\.service$")]
    private static partial Regex UnitName();

    public async Task<HostWorkloadList> ListAsync(CancellationToken token)
    {
        var found = await DiscoverAsync(token);
        var listed = found.Select(item => item.Workload).OrderByDescending(item => item.MemoryGiB)
            .ThenBy(item => item.Name, StringComparer.OrdinalIgnoreCase).ToArray();
        var running = listed.Select(item => item.Key).ToHashSet(StringComparer.Ordinal);
        var stopped = (await ReadStateAsync(token)).Where(item => !running.Contains(item.Key))
            .OrderByDescending(item => item.StoppedAtUtc).ToArray();
        return new HostWorkloadList(listed, stopped);
    }

    public async Task<HostWorkloadResult> StopAsync(string key, bool disableAtBoot, CancellationToken token)
    {
        await _gate.WaitAsync(token);
        try
        {
            var item = (await DiscoverAsync(token)).FirstOrDefault(entry => entry.Workload.Key == key)
                ?? throw new KeyNotFoundException("It is no longer running: refresh the list.");
            var workload = item.Workload;
            if (workload.Protected is { } reason) throw new InvalidOperationException(workload.Name + " cannot be stopped from here. " + reason);

            var disabled = false;
            string? restartPolicy = null;
            var note = "";
            if (workload.Kind == "process")
            {
                // SIGTERM through libc: a "kill" program is not there on every host.
                if (Kill(item.Pid!.Value, 15) != 0)
                    throw new InvalidOperationException($"The system refused to stop {workload.Name} (error {Marshal.GetLastPInvokeError()}).");
                return new($"Asked {workload.Name} to stop. It was started by hand or by a session, so it cannot be restarted or disabled from here.");
            }
            if (workload.Kind == "container")
            {
                restartPolicy = (await InspectContainersAsync([workload.Name], token)).FirstOrDefault()?.RestartPolicy;
                await RequireAsync(options.DockerExecutable, ["stop", workload.Name], token);
                if (disableAtBoot)
                {
                    await RequireAsync(options.DockerExecutable, ["update", "--restart=no", workload.Name], token);
                    disabled = true;
                }
            }
            else
            {
                var scope = await ScopeAsync(item.Uid, token);
                await RequireAsync(SystemctlExecutable, [.. scope, "stop", item.Unit!], token);
                if (disableAtBoot)
                {
                    if (workload.StartsAtBoot == true)
                    {
                        await RequireAsync(SystemctlExecutable, [.. scope, "disable", item.Unit!], token);
                        disabled = true;
                    }
                    else note = " It was not set to start at boot; another service may still start it.";
                }
            }

            var state = (await ReadStateAsync(token)).Where(entry => entry.Key != key).ToList();
            state.Add(new StoppedWorkload(key, workload.Kind, workload.Name, workload.User, disabled, restartPolicy, DateTimeOffset.UtcNow));
            await WriteStateAsync(state, token);
            return new($"{workload.Name} stopped" + (disabled ? " and will not start at boot." : ".") + note);
        }
        finally { _gate.Release(); }
    }

    public async Task<HostWorkloadResult> RestoreAsync(string key, CancellationToken token)
    {
        await _gate.WaitAsync(token);
        try
        {
            var state = await ReadStateAsync(token);
            var entry = state.FirstOrDefault(item => item.Key == key)
                ?? throw new KeyNotFoundException("It was not stopped from here.");
            if (entry.Kind == "container")
            {
                if (entry.DisabledAtBoot && entry.RestartPolicy is "always" or "unless-stopped" or "on-failure")
                    await RequireAsync(options.DockerExecutable, ["update", "--restart=" + entry.RestartPolicy, entry.Name], token);
                await RequireAsync(options.DockerExecutable, ["start", entry.Name], token);
            }
            else
            {
                var uid = entry.Kind == "user-service" && uint.TryParse(entry.Key.Split(':')[1], out var id) ? id : (uint?)null;
                var scope = await ScopeAsync(uid, token);
                if (entry.DisabledAtBoot) await RequireAsync(SystemctlExecutable, [.. scope, "enable", entry.Name], token);
                await RequireAsync(SystemctlExecutable, [.. scope, "start", entry.Name], token);
            }
            await WriteStateAsync(state.Where(item => item.Key != key).ToList(), token);
            return new($"{entry.Name} started again" + (entry.DisabledAtBoot ? " and set to start at boot as before." : "."));
        }
        finally { _gate.Release(); }
    }

    private async Task<IReadOnlyList<Found>> DiscoverAsync(CancellationToken token)
    {
        var managed = (await registry.ReadAsync(token)).Select(record => "llmproxy-" + record.InstallationId).ToHashSet(StringComparer.Ordinal);
        var processes = HostProcessReader.Read(ProcRoot);
        var gpu = (await diagnostics.ReadGpuProcessesAsync([], token))
            .GroupBy(item => item.Pid).ToDictionary(group => group.Key, group => group.Sum(item => item.ReportedGpuMemoryGiB ?? 0));
        double Memory(HostProcessSample process) => process.MemoryGiB + gpu.GetValueOrDefault(process.Pid);
        var ports = ListeningSockets.ByProcess(processes.Select(process => process.Pid), ProcRoot);
        var users = Users();
        var result = new List<Found>();

        IReadOnlyList<ListeningPort> PortsOf(IEnumerable<HostProcessSample> group) => group
            .SelectMany(process => ports.GetValueOrDefault(process.Pid) ?? [])
            .Distinct().OrderBy(port => port.Port).ThenBy(port => port.Address, StringComparer.Ordinal).ToArray();
        bool Listed(double memory, IReadOnlyList<ListeningPort> open) => memory >= ListedMemoryGiB || open.Any(port => port.Network);
        string? User(uint? uid) => uid is { } id ? users.GetValueOrDefault(id) ?? id.ToString(CultureInfo.InvariantCulture) : null;

        var host = processes.Where(process => process.ContainerId is null).ToArray();
        foreach (var group in host.Where(process => process.Unit?.EndsWith(".service", StringComparison.Ordinal) == true)
                     .GroupBy(process => (process.Unit, User: process.UserUnit ? Uid(process.Pid) : null)))
        {
            var unit = group.Key.Unit!;
            var open = PortsOf(group);
            var memory = group.Sum(Memory);
            if (!UnitName().IsMatch(unit) || !Listed(memory, open)) continue;
            var uid = group.Key.User;
            var names = string.Join(", ", group.OrderByDescending(Memory).Select(process => process.Name).Distinct().Take(3));
            var key = uid is { } owner ? $"user:{owner.ToString(CultureInfo.InvariantCulture)}:{unit}" : "service:" + unit;
            var protection = HostWorkloadProtection.ForUnit(unit) ??
                group.Select(process => HostWorkloadProtection.ForProgram(process.Name)).FirstOrDefault(reason => reason is not null);
            result.Add(new Found(new HostWorkload(key, uid is null ? "service" : "user-service", unit, names,
                User(uid ?? Uid(group.First().Pid)), Round(memory), await StartsAtBootAsync(unit, uid, token), open, protection), unit, uid, null));
        }

        // Started by hand, from a terminal or by a desktop session: there is no service to stop or disable.
        foreach (var process in host.Where(process => process.Unit?.EndsWith(".service", StringComparison.Ordinal) != true))
        {
            var open = PortsOf([process]);
            var memory = Memory(process);
            if (!Listed(memory, open) || Start(process.Pid) is not { } started) continue;
            var key = string.Create(CultureInfo.InvariantCulture, $"process:{process.Pid}:{started}");
            var protection = process.Pid == 1 || process.Pid == Environment.ProcessId
                ? "Part of the operating system or desktop." : HostWorkloadProtection.ForProgram(process.Name);
            result.Add(new Found(new HostWorkload(key, "process", process.Name, null, User(Uid(process.Pid)), Round(memory),
                null, open, protection), null, null, process.Pid));
        }

        try { await AddContainersAsync(result, managed, processes, PortsOf, Memory, token); }
        catch (Exception error) when (error is InvalidOperationException or TimeoutException or System.ComponentModel.Win32Exception)
        {
            // Without Docker the services and processes are still worth showing.
        }
        return result;
    }

    private async Task AddContainersAsync(List<Found> result, IReadOnlySet<string> managed, IReadOnlyList<HostProcessSample> processes,
        Func<IEnumerable<HostProcessSample>, IReadOnlyList<ListeningPort>> portsOf, Func<HostProcessSample, double> memory, CancellationToken token)
    {
        var list = await runner.RunAsync(options.DockerExecutable, ["ps", "--no-trunc", "--format", "{{.ID}} {{.Names}}"], TimeSpan.FromSeconds(15), token);
        if (!list.Success) return;
        var ids = HostProcessReader.ParseContainerIds(list.StandardOutput).Where(item => !managed.Contains(item.Value)).ToArray();
        var inspected = (await InspectContainersAsync(ids.Select(item => item.Value).ToArray(), token)).ToDictionary(item => item.Name, StringComparer.Ordinal);
        foreach (var (id, name) in ids)
        {
            if (!inspected.TryGetValue(name, out var container) || !container.Running) continue;
            var members = processes.Where(process => process.ContainerId == id).ToArray();
            var open = container.Ports.Concat(portsOf(members)).Distinct().OrderBy(port => port.Port).ToArray();
            result.Add(new Found(new HostWorkload("container:" + name, "container", name,
                string.Join(", ", members.OrderByDescending(memory).Select(process => process.Name).Distinct().Take(3)), null,
                Round(members.Sum(memory)), container.RestartPolicy is "always" or "unless-stopped", open,
                HostWorkloadProtection.ForContainer(name, container.ComposeProject)), null, null, null));
        }
    }

    private async Task<IReadOnlyList<Container>> InspectContainersAsync(IReadOnlyList<string> names, CancellationToken token)
    {
        if (names.Count == 0) return [];
        var result = await runner.RunAsync(options.DockerExecutable,
            ["inspect", "--format", "{{.Name}}\t{{.State.Running}}\t{{.HostConfig.RestartPolicy.Name}}\t{{json .NetworkSettings.Ports}}\t{{index .Config.Labels \"com.docker.compose.project\"}}", .. names],
            TimeSpan.FromSeconds(20), token);
        return ParseInspect(result.StandardOutput);
    }

    private static IReadOnlyList<Container> ParseInspect(string output)
    {
        var result = new List<Container>();
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = line.Split('\t');
            if (parts.Length >= 4)
                result.Add(new Container(parts[0].TrimStart('/'), parts[1] == "true", parts[2], PublishedPorts(parts[3]),
                    parts.Length > 4 ? parts[4] : null));
        }
        return result;
    }

    internal static IReadOnlyList<ListeningPort> PublishedPorts(string json)
    {
        var result = new List<ListeningPort>();
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object) return result;
            foreach (var bindings in document.RootElement.EnumerateObject().Where(item => item.Value.ValueKind == JsonValueKind.Array))
                foreach (var binding in bindings.Value.EnumerateArray())
                    if (binding.TryGetProperty("HostPort", out var hostPort) && int.TryParse(hostPort.GetString(), out var port))
                    {
                        var address = binding.TryGetProperty("HostIp", out var hostIp) && !string.IsNullOrEmpty(hostIp.GetString())
                            ? hostIp.GetString()! : "0.0.0.0";
                        result.Add(new ListeningPort(address, port, !IPAddress.TryParse(address, out var parsed) || !IPAddress.IsLoopback(parsed)));
                    }
        }
        catch (JsonException) { }
        return result.Distinct().ToArray();
    }

    private async Task<bool?> StartsAtBootAsync(string unit, uint? uid, CancellationToken token)
    {
        try
        {
            var scope = await ScopeAsync(uid, token);
            var result = await runner.RunAsync(SystemctlExecutable, [.. scope, "is-enabled", unit], TimeSpan.FromSeconds(10), token);
            return result.StandardOutput.Trim() switch
            {
                "enabled" or "enabled-runtime" => true,
                "disabled" => false,
                _ => null
            };
        }
        catch (Exception error) when (error is InvalidOperationException or TimeoutException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    private Task<string[]> ScopeAsync(uint? uid, CancellationToken token)
    {
        if (uid is not { } id) return Task.FromResult(Array.Empty<string>());
        var user = Users().GetValueOrDefault(id) ?? throw new InvalidOperationException("The user of this service is unknown.");
        return Task.FromResult(new[] { "--user", "--machine=" + user + "@.host" });
    }

    private async Task RequireAsync(string executable, IReadOnlyList<string> arguments, CancellationToken token)
    {
        var result = await runner.RunAsync(executable, arguments, TimeSpan.FromMinutes(2), token);
        if (result.Success) return;
        var error = result.StandardError.Trim();
        throw new InvalidOperationException(error.Length > 500 ? error[..500] : error.Length == 0 ? $"{executable} failed ({result.ExitCode})." : error);
    }

    private IReadOnlyDictionary<uint, string> Users()
    {
        var result = new Dictionary<uint, string>();
        try
        {
            foreach (var line in File.ReadLines(PasswdPath))
            {
                var fields = line.Split(':');
                if (fields.Length > 2 && uint.TryParse(fields[2], out var uid)) result.TryAdd(uid, fields[0]);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        return result;
    }

    private uint? Uid(int pid)
    {
        try
        {
            var line = File.ReadLines(Path.Combine(ProcRoot, pid.ToString(CultureInfo.InvariantCulture), "status"))
                .FirstOrDefault(item => item.StartsWith("Uid:", StringComparison.Ordinal));
            return line is not null && uint.TryParse(line[4..].Split('\t', StringSplitOptions.RemoveEmptyEntries)[0], out var uid) ? uid : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Start time in clock ticks: with the PID it names one process even after PIDs are reused.</summary>
    private long? Start(int pid)
    {
        try
        {
            var stat = File.ReadAllText(Path.Combine(ProcRoot, pid.ToString(CultureInfo.InvariantCulture), "stat"));
            var fields = stat[(stat.LastIndexOf(')') + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return fields.Length > 19 && long.TryParse(fields[19], out var ticks) ? ticks : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }

    private static double Round(double value) => Math.Round(value, 1);

    private async Task<List<StoppedWorkload>> ReadStateAsync(CancellationToken token) =>
        await AgentStateFile.ReadListAsync<StoppedWorkload>(StatePath, Json, null, token);

    private async Task WriteStateAsync(List<StoppedWorkload> state, CancellationToken token)
    {
        Directory.CreateDirectory(options.DataDirectory);
        var temporary = StatePath + ".tmp";
        await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(state, Json), token);
        File.Move(temporary, StatePath, overwrite: true);
    }
}
