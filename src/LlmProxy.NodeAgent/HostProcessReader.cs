using System.Globalization;
using System.Text.RegularExpressions;

namespace LlmProxy.NodeAgent;

public sealed record HostProcessSample(int Pid, string Name, string? ContainerId, string? Unit, double MemoryGiB, bool UserUnit = false);
public sealed record MemoryAttribution(IReadOnlyList<ResourceContainer> Containers,
    IReadOnlyList<HostGpuProcess> GpuProcesses, IReadOnlyList<HostProcess>? HostProcesses,
    double? HostProcessMemoryGiB);

/// <summary>
/// Reads who holds host memory from /proc: the container (from the cgroup) or the systemd unit of each process.
/// Memory is anonymous plus shared RSS, so file cache the kernel can reclaim is not counted. Command lines are
/// never read: they can carry tokens.
/// </summary>
public static class HostProcessReader
{
    private const int ListedHostProcesses = 12;
    private static readonly Regex ContainerCgroup = new(@"[0-9a-f]{64}",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static IReadOnlyList<HostProcessSample> Read(string procRoot = "/proc")
    {
        var result = new List<HostProcessSample>();
        if (!Directory.Exists(procRoot)) return result;
        foreach (var directory in Directory.EnumerateDirectories(procRoot))
        {
            if (!int.TryParse(Path.GetFileName(directory), NumberStyles.None, CultureInfo.InvariantCulture, out var pid))
                continue;
            try
            {
                string? name = null;
                long kib = 0;
                foreach (var line in File.ReadLines(Path.Combine(directory, "status")))
                {
                    if (line.StartsWith("Name:", StringComparison.Ordinal)) name = line[5..].Trim();
                    else if (line.StartsWith("RssAnon:", StringComparison.Ordinal) ||
                             line.StartsWith("RssShmem:", StringComparison.Ordinal))
                    {
                        var value = line[(line.IndexOf(':') + 1)..].Replace("kB", "", StringComparison.Ordinal).Trim();
                        if (long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var part)) kib += part;
                    }
                }
                var cgroup = File.ReadAllText(Path.Combine(directory, "cgroup"));
                var container = ContainerCgroup.Match(cgroup);
                result.Add(new HostProcessSample(pid, string.IsNullOrEmpty(name) ? "unknown" : name,
                    container.Success ? container.Value : null, Unit(cgroup), kib / (1024d * 1024),
                    cgroup.Contains("/user@", StringComparison.Ordinal)));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // The process ended while it was being read.
            }
        }
        return result;
    }

    private static string? Unit(string cgroup) => cgroup
        .Split(['\n', '/'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .LastOrDefault(part => part.EndsWith(".service", StringComparison.Ordinal) ||
                               part.EndsWith(".scope", StringComparison.Ordinal));

    /// <summary>Lines of <c>docker ps --no-trunc --format "{{.ID}} {{.Names}}"</c>, as container ID to name.</summary>
    public static IReadOnlyDictionary<string, string> ParseContainerIds(string output) => output
        .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(line => line.Split(' ', 2, StringSplitOptions.TrimEntries))
        .Where(parts => parts.Length == 2)
        .GroupBy(parts => parts[0], StringComparer.Ordinal)
        .ToDictionary(group => group.Key, group => group.First()[1], StringComparer.Ordinal);

    public static MemoryAttribution Attribute(IReadOnlyList<HostProcessSample> processes,
        IReadOnlyDictionary<string, string> containerNames, IReadOnlyList<ResourceContainer> containers,
        IReadOnlyList<HostGpuProcess> gpuProcesses)
    {
        var byPid = processes.ToDictionary(process => process.Pid);
        string? Container(HostProcessSample process) =>
            process.ContainerId is { } id && containerNames.TryGetValue(id, out var name) ? name : null;

        var gpu = gpuProcesses.Select(item => byPid.TryGetValue(item.Pid, out var process)
            ? item with { ContainerName = Container(process), Unit = process.Unit }
            : item).ToArray();
        var ram = processes.Where(process => Container(process) is not null)
            .GroupBy(process => Container(process)!, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Sum(process => process.MemoryGiB), StringComparer.Ordinal);
        var attributed = containers.Select(container => container with
        {
            ProcessMemoryGiB = ram.GetValueOrDefault(container.Name),
            GpuMemoryGiB = gpu.Where(item => item.ContainerName == container.Name).Sum(item => item.ReportedGpuMemoryGiB ?? 0)
        }).ToArray();

        var outside = processes.Where(process => process.ContainerId is null && process.MemoryGiB > 0).ToArray();
        return new MemoryAttribution(attributed, gpu,
            outside.OrderByDescending(process => process.MemoryGiB).Take(ListedHostProcesses)
                .Select(process => new HostProcess(process.Pid, process.Name, process.Unit, process.MemoryGiB)).ToArray(),
            outside.Sum(process => process.MemoryGiB));
    }
}
