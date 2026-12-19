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
            public string KeptEffect;
            public long WaitUntil;
            public bool Seen;
        }

        private SceneSession _session;
        private string _appliedEffect;
        private bool _readingEffect, _stoppingScenes, _returnToDefault;

        private static bool MatchesPrimary(string path, string exe)
        {
            string target = AppCatalog.ResolveTarget(path);
            if (string.IsNullOrEmpty(target)) return false;
            if (target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                return string.Equals(target, exe, StringComparison.OrdinalIgnoreCase);
            return AppMatch.Matches(path, exe);
        }

        private void StartGroupScene(AppList group, bool seen = false)
        {
            var primary = group?.Primary();
            if (!S.SignalRgbEnabled || primary == null || _stoppingScenes) return;
            if (group.EffectiveSceneMode() == "Global" && string.IsNullOrWhiteSpace(S.NormalEffect)) return;
            if (_session?.Group == group && _session.Path == primary.Path)
            {
                _session.Seen |= seen;
                return;
            }
            // Only the most recent primary owns the scene. Older groups and
            // launch companions must not prevent a return to the user's default.
            _session = new SceneSession
            {
                Group = group, Path = primary.Path, Seen = seen,
                KeptEffect = _appliedEffect == S.AlertEffect ? null : _appliedEffect,
                WaitUntil = Environment.TickCount64 + 45000
            };
            _returnToDefault = false;
            SyncEffects();
        }

        private void FocusGroupScene(string exe)
        {
            if (!S.SignalRgbEnabled) return;
            if (_session != null)
            {
                if (MatchesPrimary(_session.Path, exe)) { _session.Seen = true; return; }
                if (_session.Group.Apps.Any(a => AppMatch.Matches(a.Path, exe))) return;
            }
            var group = S.Lists.FirstOrDefault(l => l.AutoContext && l.EffectiveSceneMode() != "Global"
                && l.Primary() is AppEntry app && MatchesPrimary(app.Path, exe));
            if (group != null) StartGroupScene(group, true);
        }

        private void CheckGroupScenes(HashSet<string> running)
        {
            var session = _session;
            if (session == null || _stoppingScenes) return;
            if (running.Any(exe => MatchesPrimary(session.Path, exe))) session.Seen = true;
            else if (session.Seen || session.WaitUntil <= Environment.TickCount64)
            {
                _session = null;
                _returnToDefault = true;
            }
            SyncEffects();
        }

        internal void SyncEffects()
        {
            if (_session != null && (_stoppingScenes || !S.SignalRgbEnabled || !S.Lists.Contains(_session.Group)
                || _session.Group.Primary()?.Path != _session.Path))
            {
                _session = null;
                _returnToDefault = true;
            }
            if (_readingEffect) return;
            string next = null;
            if (S.SignalRgbEnabled && !_stoppingScenes)
            {
                if (S.AlertsEnabled && (VM.Cpu.IsAlert || VM.Gpu.IsAlert || VM.Ram.IsAlert)
                    && !string.IsNullOrWhiteSpace(S.AlertEffect)) next = S.AlertEffect;
                else if (_session != null && _session.Group.EffectiveSceneMode() != "Global")
                {
                    next = _session.Group.EffectiveSceneMode() == "Custom" && !string.IsNullOrWhiteSpace(_session.Group.Effect)
                        ? _session.Group.Effect : _session.KeptEffect;
                }
                else if (_game.Active && S.GameModeEnabled && !string.IsNullOrWhiteSpace(S.GameEffect)) next = S.GameEffect;
            }
            if (next == null)
            {
                if (_appliedEffect != null || _returnToDefault)
                {
                    var restore = _returnToDefault && !string.IsNullOrWhiteSpace(S.NormalEffect)
                        ? S.NormalEffect : _effectBeforeOverride;
                    if (string.IsNullOrWhiteSpace(restore)) restore = S.NormalEffect;
                    if (!string.IsNullOrWhiteSpace(restore)) SignalRgbService.ApplyEffect(restore);
                }
                _returnToDefault = false;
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
            SyncEffects();
        }
    }
}
