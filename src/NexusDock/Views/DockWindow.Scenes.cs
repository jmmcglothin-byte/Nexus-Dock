using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using NexusDock.Models;
using NexusDock.Services;

namespace NexusDock.Views
{
    public partial class DockWindow
    {
        private sealed class SceneSession
        {
            public AppList Group;
            public string Path;
            public long WaitUntil;
            public bool Seen;
        }

        private readonly List<SceneSession> _sessions = new();
        private string _appliedEffect;
        private bool _readingEffect, _stoppingScenes;

        private static bool MatchesPrimary(AppList list, string exe)
        {
            var primary = list.Primary();
            if (primary == null) return false;
            if (list.TriggerApps.Any(trigger => string.Equals(trigger, System.IO.Path.GetFileName(exe), StringComparison.OrdinalIgnoreCase)))
                return true;
            string target = AppCatalog.ResolveTarget(primary.Path);
            return string.Equals(target, exe, StringComparison.OrdinalIgnoreCase) ||
                (target != null && !target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && AppMatch.Matches(primary.Path, exe));
        }

        private void StartGroupScene(AppList group)
        {
            if (!S.SignalRgbEnabled || string.IsNullOrWhiteSpace(group?.Effect) || group.Primary() == null) return;
            _sessions.RemoveAll(s => s.Group == group);
            _sessions.Add(new SceneSession
            {
                Group = group, Path = group.Primary().Path,
                WaitUntil = Environment.TickCount64 + 45000
            });
            SyncEffects();
        }

        private void FocusGroupScene(string exe)
        {
            if (!S.SignalRgbEnabled) return;
            var current = _sessions.LastOrDefault()?.Group;
            if (current != null && current.Apps.Any(a => AppMatch.Matches(a.Path, exe))) return;
            var group = S.Lists.FirstOrDefault(l => l.AutoContext && !string.IsNullOrWhiteSpace(l.Effect) && MatchesPrimary(l, exe));
            if (group != null && group != current) StartGroupScene(group);
        }

        private void CheckGroupScenes(HashSet<string> running)
        {
            if (!S.SignalRgbEnabled || _stoppingScenes) return;
            for (int i = _sessions.Count - 1; i >= 0; --i)
            {
                var session = _sessions[i];
                if (running.Any(exe => MatchesPrimary(session.Group, exe))) session.Seen = true;
                else if (session.Seen || session.WaitUntil <= Environment.TickCount64) _sessions.RemoveAt(i);
            }
            SyncEffects();
        }

        private void SyncEffects()
        {
            _sessions.RemoveAll(s => !S.SignalRgbEnabled || !S.Lists.Contains(s.Group) ||
                s.Group.Primary()?.Path != s.Path || string.IsNullOrWhiteSpace(s.Group.Effect));
            if (_readingEffect) return;
            string next = null;
            if (S.SignalRgbEnabled && !_stoppingScenes)
            {
                if (S.AlertsEnabled && (VM.Cpu.IsAlert || VM.Gpu.IsAlert || VM.Ram.IsAlert)
                    && !string.IsNullOrWhiteSpace(S.AlertEffect)) next = S.AlertEffect;
                else if (_sessions.Count > 0) next = _sessions[^1].Group.Effect;
                else if (_game.Active && S.GameModeEnabled && !string.IsNullOrWhiteSpace(S.GameEffect)) next = S.GameEffect;
            }
            if (next == null)
            {
                if (_appliedEffect != null)
                    SignalRgbService.ApplyEffect(string.IsNullOrWhiteSpace(_effectBeforeOverride) ? S.NormalEffect : _effectBeforeOverride);
                _effectBeforeOverride = null;
                _appliedEffect = null;
                return;
            }
            if (_appliedEffect == next) return;
            if (_effectBeforeOverride == null)
            {
                _ = ReadPreviousEffectAsync();
                return;
            }
            SignalRgbService.ApplyEffect(next);
            _appliedEffect = next;
        }

        private async Task ReadPreviousEffectAsync()
        {
            _readingEffect = true;
            _effectBeforeOverride = await SignalRgbService.GetCurrentEffectAsync() ?? "";
            _readingEffect = false;
            // The user could switch groups or quit while SignalRGB answers.
            SyncEffects();
        }
    }
}
