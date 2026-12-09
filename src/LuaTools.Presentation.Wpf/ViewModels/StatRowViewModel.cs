using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using LuaTools.Infrastructure.GameData;

namespace LuaTools.Presentation.ViewModels;

/// <summary>One plain stat row. Edited as text so a half-typed number isn't fought by the binding.</summary>
public partial class StatRowViewModel : ObservableObject
{
    public StatInfo Info { get; }
    private double _original;

    public StatRowViewModel(StatInfo info)
    {
        Info = info;
        _original = info.Value;
        _text = Format(info.Value);
    }

    [ObservableProperty][NotifyPropertyChangedFor(nameof(IsDirty), nameof(IsValid))] private string _text;

    /// <summary>The typed value, or null if it isn't a number (or isn't a whole one for an int stat).</summary>
    public double? Parsed
    {
        get
        {
            if (Info.IsFloat)
            {
                return double.TryParse(Text, NumberStyles.Float, CultureInfo.CurrentCulture, out double f)
                    || double.TryParse(Text, NumberStyles.Float, CultureInfo.InvariantCulture, out f) ? f : null;
            }
            // Int stats reject decimals outright, which doubles as the whole-number check without a float compare.
            return long.TryParse(Text, NumberStyles.Integer, CultureInfo.CurrentCulture, out long n)
                || long.TryParse(Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out n) ? n : null;
        }
    }

    public bool IsValid => Parsed is not null;
#pragma warning disable S1244 // Exact equality is the point of a dirty check: not dirty means "exactly the value we loaded".
    public bool IsDirty => Parsed is { } v && !v.Equals(_original);
#pragma warning restore S1244
    public bool IsReadOnly => Info.Protected;

    public void Commit() { _original = Parsed ?? _original; OnPropertyChanged(nameof(IsDirty)); }

    private string Format(double v) => Info.IsFloat ? v.ToString("0.###", CultureInfo.CurrentCulture) : ((long)v).ToString(CultureInfo.CurrentCulture);
}
