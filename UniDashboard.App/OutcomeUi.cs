using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using UniDashboard.Core.Calendar;
using UniDashboard.Core.Univie;

namespace UniDashboard.App;

/// <summary>Shared look and controls for "how did the exam go".</summary>
static class OutcomeUi
{
    public static string Glyph(ExamOutcome o) => o switch
    {
        ExamOutcome.Passed => "✔", ExamOutcome.Failed => "✖", ExamOutcome.Missed => "∅", ExamOutcome.Cancelled => "⊘", _ => "…",
    };

    public static string Label(ExamAttempt a)
    {
        var text = a.Outcome != ExamOutcome.Pending ? a.Outcome.ToString()
            : a.Day > DateOnly.FromDateTime(DateTime.Today) ? "Upcoming" : "Awaiting result";
        return $"{Glyph(a.Outcome)} {text}" + (string.IsNullOrWhiteSpace(a.Grade) ? "" : $" · grade {a.Grade}");
    }

    /// <summary>The stored attempt of this exam date, or a new unsaved one.</summary>
    public static ExamAttempt For(IEnumerable<ExamAttempt> all, ExamRecord x, string title)
    {
        var day = CalendarModel.DayOf(x.Begin);
        if (all.FirstOrDefault(a => a.EnrolmentKey == x.EnrolmentKey && a.Day == day) is { } hit) return hit;
        var lvNr = x.EnrolmentKey.Split('-')[0];
        return new() { EnrolmentKey = x.EnrolmentKey, Day = day, Title = title, Number = ExamAttempt.IsCourseNumber(lvNr) ? lvNr : "" };
    }

    /// <summary>"Automatic" follows u:space; anything else is the student's own mark.</summary>
    public static ComboBox Picker(ExamAttempt a, Action changed)
    {
        var box = new ComboBox { MinWidth = 190, VerticalAlignment = VerticalAlignment.Center };
        ExamOutcome?[] values = [null, ExamOutcome.Passed, ExamOutcome.Failed, ExamOutcome.Missed, ExamOutcome.Cancelled];
        foreach (var v in values)
            box.Items.Add(v is { } o ? o.ToString() : a.Auto == ExamOutcome.Pending ? "Automatic" : $"Automatic ({a.Auto})");
        box.SelectedIndex = Array.IndexOf(values, a.Manual);
        box.SelectionChanged += (_, _) =>
        {
            if (box.SelectedIndex < 0 || values[box.SelectedIndex] == a.Manual) return;
            App.Current.Db.MarkExam(a, values[box.SelectedIndex]);
            // Rebuild the page after the drop-down has closed.
            box.DispatcherQueue.TryEnqueue(() => changed());
        };
        return box;
    }
}
