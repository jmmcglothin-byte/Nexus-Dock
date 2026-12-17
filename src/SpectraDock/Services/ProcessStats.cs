using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;

namespace SpectraDock.Services
{
    public class ProcessUsage
    {
        public int Pid { get; set; }
        public string Name { get; set; }
        public string Value { get; set; }
        public double Sort { get; set; }
    }

    /// <summary>"Who's hogging it?" — top processes by CPU, RAM or GPU. Call from a background thread.</summary>
    public static class ProcessStats
    {
        public static List<ProcessUsage> TopCpu(int count = 3)
        {
            var first = new Dictionary<int, (string name, TimeSpan cpu)>();
            foreach (var p in Process.GetProcesses())
            {
                try { first[p.Id] = (p.ProcessName, p.TotalProcessorTime); } catch { }
                finally { p.Dispose(); }
            }
            var sw = Stopwatch.StartNew();
            Thread.Sleep(800);
            double elapsedMs = sw.Elapsed.TotalMilliseconds * Environment.ProcessorCount;

            var usage = new List<ProcessUsage>();
            foreach (var p in Process.GetProcesses())
            {
                try
                {
                    if (!first.TryGetValue(p.Id, out var a) || p.Id == 0) continue;
                    double pct = (p.TotalProcessorTime - a.cpu).TotalMilliseconds / elapsedMs * 100;
                    usage.Add(new ProcessUsage { Pid = p.Id, Name = p.ProcessName, Sort = pct, Value = $"{pct:0.#}%" });
                }
                catch { }
                finally { p.Dispose(); }
            }
            return Group(usage, count, v => $"{v:0.#}%");
        }

        public static List<ProcessUsage> TopRam(int count = 3)
        {
            var usage = new List<ProcessUsage>();
            foreach (var p in Process.GetProcesses())
            {
                try
                {
                    if (p.Id == 0) continue;
                    double mb = p.WorkingSet64 / 1048576.0;
                    usage.Add(new ProcessUsage { Pid = p.Id, Name = p.ProcessName, Sort = mb });
                }
                catch { }
                finally { p.Dispose(); }
            }
            return Group(usage, count, v => v >= 1024 ? $"{v / 1024:0.0} GB" : $"{v:0} MB");
        }

        public static List<ProcessUsage> TopGpu(int count = 3)
        {
            var usage = new List<ProcessUsage>();
            try
            {
                var cat = new PerformanceCounterCategory("GPU Engine");
                var counters = new List<(int pid, PerformanceCounter pc)>();
                foreach (string inst in cat.GetInstanceNames())
                {
                    if (!inst.Contains("engtype_3D")) continue;
                    int pidStart = inst.IndexOf("pid_", StringComparison.Ordinal);
                    if (pidStart < 0) continue;
                    int pidEnd = inst.IndexOf('_', pidStart + 4);
                    if (!int.TryParse(inst.Substring(pidStart + 4, pidEnd - pidStart - 4), out int pid)) continue;
                    var pc = new PerformanceCounter("GPU Engine", "Utilization Percentage", inst, true);
                    pc.NextValue();
                    counters.Add((pid, pc));
                }
                Thread.Sleep(800);
                foreach (var g in counters.GroupBy(c => c.pid))
                {
                    double v = g.Sum(c => { try { return c.pc.NextValue(); } catch { return 0f; } });
                    string name;
                    try { using var p = Process.GetProcessById(g.Key); name = p.ProcessName; } catch { continue; }
                    usage.Add(new ProcessUsage { Pid = g.Key, Name = name, Sort = v });
                }
                foreach (var c in counters) c.pc.Dispose();
            }
            catch (Exception ex) { Log.Error("GPU usage counters", ex); }
            return Group(usage, count, v => $"{v:0.#}%");
        }

        // Combine processes with the same name (browsers run dozens) but keep the biggest pid for "End".
        private static List<ProcessUsage> Group(List<ProcessUsage> all, int count, Func<double, string> fmt)
        {
            return all.Where(u => u.Name != "Idle" && u.Name != "System" && u.Name != "Memory Compression")
                .GroupBy(u => u.Name)
                .Select(g => new ProcessUsage
                {
                    Name = g.Key,
                    Pid = g.OrderByDescending(x => x.Sort).First().Pid,
                    Sort = g.Sum(x => x.Sort)
                })
                .OrderByDescending(u => u.Sort)
                .Take(count)
                .Select(u => { u.Value = fmt(u.Sort); return u; })
                .ToList();
        }

        /// <summary>Ends every process with this name (e.g. all chrome.exe processes).</summary>
        public static int EndByName(string name)
        {
            int ended = 0;
            foreach (var p in Process.GetProcessesByName(name))
            {
                try { p.Kill(); ended++; } catch { }
                finally { p.Dispose(); }
            }
            return ended;
        }
    }
}
