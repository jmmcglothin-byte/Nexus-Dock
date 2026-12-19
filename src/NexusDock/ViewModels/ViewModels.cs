using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using NexusDock.Models;

namespace NexusDock.ViewModels
{
    public abstract class Observable : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;
        protected bool Set<T>(ref T field, T value, [CallerMemberName] string name = null)
        {
            if (EqualityComparer<T>.Default.Equals(field, value)) return false;
            field = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
            return true;
        }
        protected void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    public class AppItemVM : Observable
    {
        public AppEntry Entry { get; }
        public string Path => Entry.Path;
        public string ExePath { get; }
        public int Slot { get; set; }

        private string _name; public string Name { get => _name; set => Set(ref _name, value); }
        private ImageSource _icon; public ImageSource Icon { get => _icon; set => Set(ref _icon, value); }
        private bool _running; public bool IsRunning { get => _running; set => Set(ref _running, value); }
        private Brush _underglow = Brushes.Transparent; public Brush Underglow { get => _underglow; set => Set(ref _underglow, value); }
        private double _bounce; public double Bounce { get => _bounce; set => Set(ref _bounce, value); }

        public AppItemVM(AppEntry entry, string exePath)
        {
            Entry = entry;
            ExePath = exePath;
            _name = entry.Name;
        }
    }

    public class RunningAppVM : Observable
    {
        public NexusDock.Services.RunningApp App { get; set; }
        public string Name => App.Name;
        public string Tip => App.Name + (App.HasWindow ? "" : " (running in the background)") + "\nClick to open · right-click to close";
        private ImageSource _icon; public ImageSource Icon { get => _icon; set => Set(ref _icon, value); }
        public double Dim => App.HasWindow ? 1.0 : 0.7;
    }

    public class TabVM : Observable
    {
        public string Id { get; set; }
        public string Name { get; set; }
        private object _glyph;
        public object Glyph { get => _glyph; set => Set(ref _glyph, value); }
        private bool _active; public bool IsActive { get => _active; set => Set(ref _active, value); }
    }

    public class GaugeVM : Observable
    {
        public string Kind { get; set; }   // cpu | gpu | ram
        public string Label { get; set; }
        private double _value; public double Value { get => _value; set => Set(ref _value, value); }
        private string _text = "--"; public string Text { get => _text; set => Set(ref _text, value); }
        private string _detail = ""; public string Detail { get => _detail; set => Set(ref _detail, value); }
        private Brush _brush = Brushes.Teal; public Brush Brush { get => _brush; set => Set(ref _brush, value); }
        private bool _alert; public bool IsAlert { get => _alert; set => Set(ref _alert, value); }
        public double? Reading { get; set; } // the number compared with the alert limit
        public Queue<double> History { get; } = new Queue<double>();
        public int OverLimitSeconds { get; set; }
        public DateTime LastNotified { get; set; } = DateTime.MinValue;

        public void Push(double v)
        {
            History.Enqueue(v);
            while (History.Count > 600) History.Dequeue(); // 10 minutes at 1 Hz
        }
    }

    public class DockViewModel : Observable
    {
        public ObservableCollection<AppItemVM> Apps { get; } = new ObservableCollection<AppItemVM>();
        public ObservableCollection<TabVM> Tabs { get; } = new ObservableCollection<TabVM>();
        public GaugeVM Cpu { get; } = new GaugeVM { Kind = "cpu", Label = "CPU" };
        public GaugeVM Gpu { get; } = new GaugeVM { Kind = "gpu", Label = "GPU" };
        public GaugeVM Ram { get; } = new GaugeVM { Kind = "ram", Label = "RAM" };

        private Orientation _orientation = Orientation.Horizontal;
        public Orientation PanelOrientation
        {
            get => _orientation;
            set { if (Set(ref _orientation, value)) { Raise(nameof(SepWidth)); Raise(nameof(SepHeight)); Raise(nameof(IsHorizontal)); Raise(nameof(TitleVisibility)); } }
        }
        public bool IsHorizontal => _orientation == Orientation.Horizontal;
        public double SepWidth => IsHorizontal ? 1 : 28;
        public double SepHeight => IsHorizontal ? 28 : 1;

        private double _liveDockIconSize = 24;
        public double LiveDockIconSize { get => _liveDockIconSize; set => Set(ref _liveDockIconSize, value); }

        private double _iconSize = 44;
        public double IconSize { get => _iconSize; set { if (Set(ref _iconSize, value)) { Raise(nameof(SlotSize)); Raise(nameof(IconCorner)); Raise(nameof(SlotHeight)); } } }
        public double SlotSize => _iconSize + 12;
        // SlotHeight depends on SlotSize; raised from IconSize's setter too.
        public CornerRadius IconCorner => new CornerRadius(_iconSize * 0.28);

        private Brush _primary = new SolidColorBrush(Color.FromRgb(0x2E, 0xE6, 0xC9)); public Brush PrimaryBrush { get => _primary; set => Set(ref _primary, value); }
        private Brush _accent = new SolidColorBrush(Color.FromRgb(0xFF, 0xD6, 0x0A)); public Brush AccentBrush { get => _accent; set => Set(ref _accent, value); }
        private Brush _tint = new SolidColorBrush(Color.FromArgb(80, 8, 22, 26)); public Brush TintBrush { get => _tint; set => Set(ref _tint, value); }

        private bool _showMedia; public bool ShowMedia { get => _showMedia; set { if (Set(ref _showMedia, value)) Raise(nameof(MediaVisibility)); } }
        private bool _hasMedia; public bool HasMedia { get => _hasMedia; set { if (Set(ref _hasMedia, value)) Raise(nameof(MediaVisibility)); } }
        public Visibility MediaVisibility => _showMedia && _hasMedia ? Visibility.Visible : Visibility.Collapsed;
        public Visibility TitleVisibility => IsHorizontal ? Visibility.Visible : Visibility.Collapsed;
        private string _mediaTitle = ""; public string MediaTitle { get => _mediaTitle; set => Set(ref _mediaTitle, value); }
        private string _mediaTooltip = ""; public string MediaTooltip { get => _mediaTooltip; set => Set(ref _mediaTooltip, value); }
        private string _playGlyph = ""; public string PlayGlyph { get => _playGlyph; set => Set(ref _playGlyph, value); }

        private bool _showAudio = true; public bool ShowAudio { get => _showAudio; set { if (Set(ref _showAudio, value)) Raise(nameof(AudioVisibility)); } }
        public Visibility AudioVisibility => _showAudio ? Visibility.Visible : Visibility.Collapsed;

        private Visibility _emptyHint = Visibility.Collapsed; public Visibility EmptyHint { get => _emptyHint; set => Set(ref _emptyHint, value); }
        public string OrientationGlyph => IsHorizontal ? "" : "";

        // Labels, running apps, extra buttons
        private bool _showLabels; public bool ShowLabels { get => _showLabels; set { if (Set(ref _showLabels, value)) { Raise(nameof(LabelVisibility)); Raise(nameof(SlotHeight)); } } }
        public Visibility LabelVisibility => _showLabels ? Visibility.Visible : Visibility.Collapsed;
        public double SlotHeight => SlotSize + (_showLabels ? 14 : 0);
        public ObservableCollection<RunningAppVM> RunningApps { get; } = new ObservableCollection<RunningAppVM>();
        private Visibility _runningVis = Visibility.Collapsed; public Visibility RunningVisibility { get => _runningVis; set => Set(ref _runningVis, value); }
        private Visibility _taskMgrVis = Visibility.Visible; public Visibility TaskManagerVisibility { get => _taskMgrVis; set => Set(ref _taskMgrVis, value); }
        private Visibility _powerVis = Visibility.Collapsed; public Visibility PowerVisibility { get => _powerVis; set => Set(ref _powerVis, value); }
        private Visibility _startVis = Visibility.Visible; public Visibility StartVisibility { get => _startVis; set => Set(ref _startVis, value); }

        // Downloads shelf
        private Visibility _dlVis = Visibility.Visible; public Visibility DownloadsVisibility { get => _dlVis; set => Set(ref _dlVis, value); }
        private string _dlBadge = ""; public string DownloadsBadge { get => _dlBadge; set { if (Set(ref _dlBadge, value)) Raise(nameof(DownloadsBadgeVisibility)); } }
        public Visibility DownloadsBadgeVisibility => string.IsNullOrEmpty(_dlBadge) ? Visibility.Collapsed : Visibility.Visible;

        // Connections
        private bool _showConnections = true; public bool ShowConnections { get => _showConnections; set { if (Set(ref _showConnections, value)) Raise(nameof(ConnectionsVisibility)); } }
        public Visibility ConnectionsVisibility => _showConnections ? Visibility.Visible : Visibility.Collapsed;
        private Brush _wifiBrush = Brushes.Gray; public Brush WifiBrush { get => _wifiBrush; set => Set(ref _wifiBrush, value); }
        private Brush _lanBrush = Brushes.Gray; public Brush LanBrush { get => _lanBrush; set => Set(ref _lanBrush, value); }
        private Brush _btBrush = Brushes.Gray; public Brush BtBrush { get => _btBrush; set => Set(ref _btBrush, value); }
        private string _wifiTip = "Wi-Fi"; public string WifiTip { get => _wifiTip; set => Set(ref _wifiTip, value); }
        private string _lanTip = "Ethernet"; public string LanTip { get => _lanTip; set => Set(ref _lanTip, value); }
        private string _btTip = "Bluetooth"; public string BtTip { get => _btTip; set => Set(ref _btTip, value); }
        private Visibility _wifiVis = Visibility.Collapsed; public Visibility WifiVisibility { get => _wifiVis; set => Set(ref _wifiVis, value); }
        private Visibility _lanVis = Visibility.Collapsed; public Visibility LanVisibility { get => _lanVis; set => Set(ref _lanVis, value); }
        private Visibility _btVis = Visibility.Collapsed; public Visibility BtVisibility { get => _btVis; set => Set(ref _btVis, value); }
        private string _wifiGlyph = "\uE701"; public string WifiGlyph { get => _wifiGlyph; set => Set(ref _wifiGlyph, value); }
    }
}
