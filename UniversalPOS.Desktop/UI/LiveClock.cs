using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows.Controls;
using System.Windows.Threading;

namespace UniversalPOS.Desktop.UI;

/// <summary>Keeps the day, date and time on a screen up to date every second (digits are always 0-9).</summary>
public sealed class LiveClock
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly List<(TextBlock Day, TextBlock Date, TextBlock Time)> _targets = new();

    public LiveClock()
    {
        _timer.Tick += (_, _) => Update();
        _timer.Start();
    }

    public LiveClock Bind(TextBlock day, TextBlock date, TextBlock time)
    {
        _targets.Add((day, date, time));
        Update();
        return this;
    }

    /// <summary>Call when the window closes.</summary>
    public void Stop() => _timer.Stop();

    public static string DayName(DateTime value) =>
        CultureInfo.GetCultureInfo(AppLanguage.IsArabic ? "ar-EG" : "en-US").DateTimeFormat.GetDayName(value.DayOfWeek);

    public static string DateText(DateTime value) => value.ToString("yyyy/MM/dd", CultureInfo.InvariantCulture);

    public static string TimeText(DateTime value) => value.ToString("HH:mm:ss", CultureInfo.InvariantCulture);

    private void Update()
    {
        var now = DateTime.Now;
        foreach (var (day, date, time) in _targets)
        {
            day.Text = DayName(now);
            date.Text = DateText(now);
            time.Text = TimeText(now);
        }
    }
}
