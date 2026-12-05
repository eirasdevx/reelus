using System.Globalization;

namespace ReelUs.Core.Imaging;

/// <summary>When the orange date is printed on the photo.</summary>
public enum DateStampMode
{
    /// <summary>Only films that carry a date stamp print it (and only with intensity above 0).</summary>
    Film = 0,

    /// <summary>Every photo, whatever the film or intensity.</summary>
    Always = 1,

    /// <summary>Never, not even on films with a date stamp.</summary>
    Never = 2,
}

/// <summary>What the date stamp prints. Ids are stable: they are stored in preferences.</summary>
public enum DateStampFormat
{
    /// <summary><c>'26 12 04</c> — the classic camera order.</summary>
    YearMonthDay = 0,

    /// <summary><c>04 12 '26</c></summary>
    DayMonthYear = 1,

    /// <summary><c>12 04 '26</c></summary>
    MonthDayYear = 2,

    /// <summary><c>'26 12 04  18:42</c></summary>
    YearMonthDayTime = 3,

    /// <summary><c>04 12 '26  18:42</c></summary>
    DayMonthYearTime = 4,

    /// <summary><c>18:42</c></summary>
    TimeOnly = 5,
}

/// <summary>User preference for the date stamp: when it is printed and in which format.</summary>
public sealed record DateStampOptions(DateStampMode Mode, DateStampFormat Format)
{
    /// <summary>Previous behaviour: the film decides, classic date.</summary>
    public static DateStampOptions Default { get; } = new(DateStampMode.Film, DateStampFormat.YearMonthDay);
}

/// <summary>Catalogue of date stamp formats (data, shown as choices in the camera).</summary>
public static class DateStampFormats
{
    public static IReadOnlyList<(DateStampFormat Format, string Id, string Name)> All { get; } =
    [
        (DateStampFormat.YearMonthDay, "aa-mm-dd", "Año mes día"),
        (DateStampFormat.DayMonthYear, "dd-mm-aa", "Día mes año"),
        (DateStampFormat.MonthDayYear, "mm-dd-aa", "Mes día año"),
        (DateStampFormat.YearMonthDayTime, "aa-mm-dd-hora", "Año mes día y hora"),
        (DateStampFormat.DayMonthYearTime, "dd-mm-aa-hora", "Día mes año y hora"),
        (DateStampFormat.TimeOnly, "hora", "Solo la hora"),
    ];

    /// <summary>Stored id → format; unknown ids fall back to the classic one.</summary>
    public static DateStampFormat FromId(string? id) =>
        All.FirstOrDefault(f => f.Id == id) is { Id: not null } match ? match.Format : DateStampFormat.YearMonthDay;

    public static string IdOf(DateStampFormat format) =>
        All.FirstOrDefault(f => f.Format == format) is { Id: not null } match ? match.Id : All[0].Id;

    /// <summary>The text printed for <paramref name="date"/> (invariant digits, 24 h).</summary>
    public static string Format(DateTime date, DateStampFormat format)
    {
        var c = CultureInfo.InvariantCulture;
        return format switch
        {
            DateStampFormat.DayMonthYear => string.Create(c, $"{date:dd} {date:MM} '{date:yy}"),
            DateStampFormat.MonthDayYear => string.Create(c, $"{date:MM} {date:dd} '{date:yy}"),
            DateStampFormat.YearMonthDayTime => string.Create(c, $"'{date:yy} {date:MM} {date:dd}  {date:HH}:{date:mm}"),
            DateStampFormat.DayMonthYearTime => string.Create(c, $"{date:dd} {date:MM} '{date:yy}  {date:HH}:{date:mm}"),
            DateStampFormat.TimeOnly => string.Create(c, $"{date:HH}:{date:mm}"),
            _ => string.Create(c, $"'{date:yy} {date:MM} {date:dd}"),
        };
    }
}
