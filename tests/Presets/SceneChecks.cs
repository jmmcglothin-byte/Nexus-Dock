using NexusDock.Models;

// Exercise the real LiveDock scene transitions with a simulated process list
// and a SignalRGB recorder. No Windows desktop or RGB devices are required.
namespace NexusDock.Services
{
    internal static class SignalRgbService
    {
        public static readonly List<string> Applied = new();
        public static void ApplyEffect(string scene) => Applied.Add(scene);
        public static Task<string> GetCurrentEffectAsync() => Task.FromResult("Previous");
    }

    internal static class AppCatalog
    {
        public static string ResolveTarget(string path) => path;
    }

    internal static class AppMatch
    {
        public static bool Matches(string path, string exe) => path == exe;
    }
}

namespace NexusDock.Views
{
    using NexusDock.Services;
    public partial class DockWindow
    {
        private string _effectBeforeOverride;
        private readonly Settings S = new() { SignalRgbEnabled = true, NormalEffect = "Home", AlertsEnabled = true, AlertEffect = "Warning" };
        private readonly Game _game = new();
        private sealed class Game { public bool Active { get; set; } }
        private sealed class Gauge { public bool IsAlert { get; set; } }
        private readonly (Gauge Cpu, Gauge Gpu, Gauge Ram) VM = (new(), new(), new());

        public void CheckScenes()
        {
            var group = new AppList { Effect = "Aurora", PrimaryAppPath = "game.exe" };
            group.Apps.Add(new AppEntry { Path = "chat.exe" });
            group.Apps.Add(new AppEntry { Path = "game.exe" });
            group.TriggerApps.Add("chat.exe");
            S.Lists.Add(group);
            var applied = SignalRgbService.Applied;
            void Expect(params string[] expected)
            {
                if (!applied.SequenceEqual(expected)) throw new Exception("Scene sequence: " + string.Join(", ", applied));
                applied.Clear();
            }

            StartGroupScene(group);
            CheckGroupScenes(new() { "game.exe", "chat.exe" });
            FocusGroupScene("chat.exe");
            Expect("Aurora");
            CheckGroupScenes(new() { "chat.exe" });
            Expect("Home");

            group.SceneMode = "Keep";
            StartGroupScene(group, true);
            Expect();
            CheckGroupScenes(new());
            Expect("Home");

            group.SceneMode = "Custom";
            StartGroupScene(group, true);
            VM.Cpu.IsAlert = true;
            SyncEffects();
            CheckGroupScenes(new());
            Expect("Aurora", "Warning");
            VM.Cpu.IsAlert = false;
            SyncEffects();
            Expect("Home");

            S.NormalEffect = "";
            StartGroupScene(group, true);
            CheckGroupScenes(new());
            Expect("Aurora", "Previous");
        }
    }
}
