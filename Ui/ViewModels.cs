using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using PcGuardian.Core;

namespace PcGuardian.Ui;

public sealed class ProcRow : INotifyPropertyChanged
{
    private double _ramMb;
    private double _cpuPercent;

    public ProcRow(int pid, string name, double ramMb, double cpuPercent)
    {
        Pid = pid;
        Name = name;
        _ramMb = ramMb;
        _cpuPercent = cpuPercent;
    }

    public int Pid { get; }
    public string Name { get; }

    public double RamMb
    {
        get => _ramMb;
        set
        {
            if (Math.Abs(_ramMb - value) < 0.05) return;
            _ramMb = value;
            Raise();
            Raise(nameof(RamText));
        }
    }

    public double CpuPercent
    {
        get => _cpuPercent;
        set
        {
            if (Math.Abs(_cpuPercent - value) < 0.05) return;
            _cpuPercent = value;
            Raise();
            Raise(nameof(CpuText));
        }
    }

    public string RamText => _ramMb >= 1024
        ? $"{_ramMb / 1024:F2} GB"
        : $"{_ramMb:F0} MB";

    public string CpuText => _cpuPercent < 0.5 ? "—" : $"{_cpuPercent:F0}%";

    public string IdText => Pid.ToString(CultureInfo.CurrentCulture);

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Raise([CallerMemberName] string? property = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
}

public sealed class LogItem
{
    public LogItem(string time, string text, Brush accent)
    {
        Time = time;
        Text = text;
        Accent = accent;
    }

    public string Time { get; }
    public string Text { get; }
    public Brush Accent { get; }
}

/// <summary>Linha da tela de limpeza profunda.</summary>
public sealed class CleanupRow : INotifyPropertyChanged
{
    private static readonly Brush AmberBrush = Freeze(0xF5, 0x9E, 0x0B);
    private static readonly Brush RedBrush = Freeze(0xEF, 0x44, 0x44);
    private static readonly Brush BlueBrush = Freeze(0x38, 0xBD, 0xF8);

    private bool _isSelected;
    private bool _canSelect = true;
    private bool _blocked;
    private bool _scanned;
    private long _bytes;
    private int _files;
    private string _sizeText = "—";
    private string _note = "";
    private Visibility _noteVisibility = Visibility.Collapsed;
    private string _badgeText = "";
    private Visibility _badgeVisibility = Visibility.Collapsed;
    private Brush _badgeBrush = AmberBrush;

    public CleanupRow(CleanupTarget target) => Target = target;

    public CleanupTarget Target { get; }
    public string Label => Target.Label;
    public string Description => Target.Description;
    public string Group => Target.Group;
    public long Bytes => _bytes;
    public int Files => _files;
    public bool Blocked => _blocked;
    public bool Scanned => _scanned;
    public bool IsAdminBlocked => Target.RequiresAdmin && !Optimizer.IsElevated;

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value) return;
            _isSelected = value;
            Raise();
            SelectionChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public bool CanSelect
    {
        get => _canSelect;
        private set
        {
            if (_canSelect == value) return;
            _canSelect = value;
            Raise();
        }
    }

    public string SizeText
    {
        get => _sizeText;
        private set
        {
            if (_sizeText == value) return;
            _sizeText = value;
            Raise();
        }
    }

    public string Note
    {
        get => _note;
        private set
        {
            if (_note == value) return;
            _note = value;
            Raise();
        }
    }

    public Visibility NoteVisibility
    {
        get => _noteVisibility;
        private set
        {
            if (_noteVisibility == value) return;
            _noteVisibility = value;
            Raise();
        }
    }

    public string BadgeText
    {
        get => _badgeText;
        private set
        {
            if (_badgeText == value) return;
            _badgeText = value;
            Raise();
        }
    }

    public Visibility BadgeVisibility
    {
        get => _badgeVisibility;
        private set
        {
            if (_badgeVisibility == value) return;
            _badgeVisibility = value;
            Raise();
        }
    }

    public Brush BadgeBrush
    {
        get => _badgeBrush;
        private set
        {
            if (ReferenceEquals(_badgeBrush, value)) return;
            _badgeBrush = value;
            Raise();
        }
    }

    public event EventHandler? SelectionChanged;
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Bloqueios que valem antes de medir (categoria que exige administrador).</summary>
    public void ApplyRestrictions()
    {
        if (!IsAdminBlocked) return;

        CanSelect = false;
        IsSelected = false;
        BadgeText = "admin";
        BadgeBrush = AmberBrush;
        BadgeVisibility = Visibility.Visible;
        Note = "Reinicie o Guardião como administrador para incluir esta categoria.";
        NoteVisibility = Visibility.Visible;
    }

    public void MarkScanning()
    {
        SizeText = "calculando…";
    }

    public void ApplyScan(CleanupItemResult result)
    {
        _scanned = true;
        _bytes = result.Stats.Bytes;
        _files = result.Stats.Files;
        _blocked = result.Blocked;

        if (!result.Stats.Found)
        {
            CanSelect = false;
            IsSelected = false;
            SizeText = "não encontrado";
            HideBadge();
            SetNote(result.Note);
            return;
        }

        SizeText = Optimizer.FormatBytes(result.Stats.Bytes);

        if (result.Blocked)
        {
            CanSelect = false;
            IsSelected = false;
            ShowBadge("em uso", AmberBrush);
            SetNote(result.Note);
            return;
        }

        if (IsAdminBlocked)
        {
            CanSelect = false;
            IsSelected = false;
            ShowBadge("admin", AmberBrush);
            SetNote("Reinicie o Guardião como administrador para limpar esta categoria.");
            return;
        }

        CanSelect = true;
        HideBadge();
        SetNote(result.Note);
    }

    public void MarkCleaning()
    {
        if (!CanSelect) return;
        SizeText = "limpando…";
        HideBadge();
    }

    public void ApplyClean(CleanupItemResult result)
    {
        _scanned = true;
        _bytes = 0;
        _files = 0;
        _blocked = result.Blocked;

        if (result.Blocked)
        {
            CanSelect = false;
            IsSelected = false;
            SizeText = "pulado";
            ShowBadge("em uso", AmberBrush);
            SetNote(result.Note);
            return;
        }

        if (!result.Success)
        {
            SizeText = "falhou";
            ShowBadge("erro", RedBrush);
            SetNote(result.Note);
            return;
        }

        HideBadge();
        CanSelect = true;
        IsSelected = false;
        SizeText = result.Stats.Bytes > 0
            ? $"{Optimizer.FormatBytes(result.Stats.Bytes)} liberados"
            : "nada a limpar";

        var details = $"{result.Stats.Files} arquivo(s) removido(s)";
        if (result.Stats.Skipped > 0) details += $" · {result.Stats.Skipped} em uso";
        if (!string.IsNullOrWhiteSpace(result.Note)) details += " · " + result.Note;

        SetNote(details);
    }

    private void ShowBadge(string text, Brush brush)
    {
        BadgeText = text;
        BadgeBrush = brush;
        BadgeVisibility = Visibility.Visible;
    }

    private void HideBadge() => BadgeVisibility = Visibility.Collapsed;

    private void SetNote(string? note)
    {
        Note = note ?? "";
        NoteVisibility = string.IsNullOrWhiteSpace(note) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Raise([CallerMemberName] string? property = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));

    private static Brush Freeze(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}
