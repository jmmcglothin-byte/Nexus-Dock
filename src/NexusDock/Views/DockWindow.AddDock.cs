using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using NexusDock.Models;
using NexusDock.Services;

namespace NexusDock.Views
{
    public partial class DockWindow
    {
        internal void AddToDock(IEnumerable<AppEntry> source, AppList destination = null, bool createOnly = false)
        {
            var apps = source.Where(a => !string.IsNullOrWhiteSpace(a.Path))
                .DistinctBy(a => (a.Path, a.Args)).ToList();
            if (apps.Count == 0) return;
            destination ??= S.Lists.Find(l => l.Id == S.ActiveList) ?? S.Lists.Find(l => l.Name == "Pinned");
            var dialog = new Window
            {
                Title = createOnly ? "Create LiveDock" : "Add to dock",
                Width = 440, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize,
                WindowStartupLocation = WindowStartupLocation.CenterScreen,
                Background = Ui.Panel, Foreground = Ui.Text, FontFamily = Ui.Font,
                ShowInTaskbar = false, Topmost = true
            };
            dialog.SourceInitialized += (_, _) => Ui.Glass(dialog, false);
            var root = new StackPanel { Margin = new Thickness(20) };
            dialog.Content = root;
            var heading = LiveText(apps.Count == 1 ? EntryName(apps[0]) : $"Add {apps.Count} apps", 19);
            heading.FontWeight = FontWeights.SemiBold;
            root.Children.Add(heading);
            if (apps.Count > 1)
                root.Children.Add(LiveText(string.Join(", ", apps.Select(EntryName)), 13, Ui.Dim));

            var name = new TextBox
            {
                Text = apps.Count == 1 ? EntryName(apps[0]) : "My apps",
                MaxLength = 60, Margin = new Thickness(0, 5, 0, 8), Padding = new Thickness(9, 6, 9, 6),
                Background = new SolidColorBrush(Color.FromArgb(40, 255, 255, 255)),
                Foreground = Ui.Text, BorderBrush = Ui.Line, CaretBrush = Ui.Text
            };
            var choices = new StackPanel { Margin = new Thickness(0, 14, 0, 0) };
            root.Children.Add(choices);
            bool create = createOnly;
            void NameDock()
            {
                create = true;
                choices.Children.Clear();
                choices.Children.Add(LiveText("LiveDock name", 13, Ui.Dim));
                choices.Children.Add(name);
                var note = LiveText("The first app becomes primary. You can change it in Edit group.", 12, Ui.Dim);
                note.TextWrapping = TextWrapping.Wrap;
                choices.Children.Add(note);
                var error = LiveText("", 12, Ui.Danger);
                choices.Children.Add(error);
                var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
                var cancel = Ui.Button("Cancel");
                cancel.IsCancel = true;
                var save = Ui.Button("Create LiveDock");
                save.IsDefault = true;
                save.Click += (_, _) =>
                {
                    if (name.Text.Trim().Length == 0) { error.Text = "Enter a name."; return; }
                    if (S.Lists.Any(l => string.Equals(l.Name, name.Text.Trim(), StringComparison.OrdinalIgnoreCase)))
                    {
                        error.Text = "That name is in use. Choose another name.";
                        return;
                    }
                    dialog.DialogResult = true;
                };
                buttons.Children.Add(cancel);
                buttons.Children.Add(save);
                choices.Children.Add(buttons);
                name.SelectAll();
                name.Focus();
            }
            if (createOnly) NameDock();
            else
            {
                var pin = Ui.Button("Add to " + (destination?.Name ?? "Pinned"));
                pin.IsDefault = true;
                pin.Click += (_, _) => dialog.DialogResult = true;
                choices.Children.Add(pin);
                var newDock = Ui.Button("+ Create LiveDock…");
                newDock.Click += (_, _) => NameDock();
                choices.Children.Add(newDock);
                var cancel = Ui.Button("Cancel");
                cancel.IsCancel = true;
                choices.Children.Add(cancel);
            }
            if (dialog.ShowDialog() != true) return;
            bool newList = create || destination == null;
            if (newList)
            {
                destination = new AppList
                {
                    Name = create ? name.Text.Trim() : "Pinned",
                    PrimaryAppPath = apps[0].Path, UseAppIcon = create, IconKey = "General/Folder"
                };
                S.Lists.Add(destination);
            }
            foreach (var app in apps)
                if (!destination.Apps.Any(a => string.Equals(a.Path, app.Path, Targets.IsWeb(app.Path)
                    ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase) && a.Args == app.Args))
                    destination.Apps.Add(new AppEntry { Path = app.Path, Name = EntryName(app), Args = app.Args });

            if (create)
            {
                S.LiveDock = true;
                if (S.HiddenModules.Contains(ModuleIds.Tabs)) ShowModule(ModuleIds.Tabs);
            }
            _manualList = destination.Id;
            _contextActive = false;
            _context?.UserChoseList();
            SwitchList(destination.Id);
            RebuildTabs();
            if (create)
            {
                OpenSettings("Apps");
                _settingsWindow.EditGroup(destination.Id);
            }
            else _settingsWindow?.EditGroup(destination.Id);
        }
    }
}
