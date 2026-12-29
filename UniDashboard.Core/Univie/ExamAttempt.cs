namespace UniDashboard.Core.Univie;

public enum ExamOutcome { Pending = 0, Passed = 1, Failed = 2, Missed = 3, Cancelled = 4 }

/// <summary>
/// How one exam attempt went. Kept apart from <see cref="ExamRecord"/> so a sync never wipes it: identity is the exam number
/// (u:space) or the enrolment, plus the local day. <see cref="Manual"/> (set by the student) wins over <see cref="Auto"/>.
/// </summary>
public class ExamAttempt
{
    public long Id { get; set; }
    public string Number { get; set; } = "";          // lvNr for course exams, "01-1234" style for section exams, "" if unknown
    public string EnrolmentKey { get; set; } = "";    // "" when it cannot be assigned to a course or section
    public DateOnly Day { get; set; }
    public string Title { get; set; } = "";
    public string? Grade { get; set; }                // as u:space sends it
    public double? Ects { get; set; }
    public ExamOutcome Auto { get; set; }
    public ExamOutcome? Manual { get; set; }
    public ExamOutcome Outcome => Manual ?? Auto;

    /// <summary>Austrian grades: 1–4 passed, 5 failed. Anything else stays open until the student marks it.</summary>
    public static ExamOutcome Derive(string? grade, bool noShow, bool cancelled)
    {
        if (noShow) return ExamOutcome.Missed;
        return grade?.Trim() switch
        {
            "1" or "2" or "3" or "4" => ExamOutcome.Passed,
            "5" => ExamOutcome.Failed,
            null or "" when cancelled => ExamOutcome.Cancelled,
            _ => ExamOutcome.Pending,
        };
    }

    public static bool IsCourseNumber(string number) => number.Length == 6 && number.All(char.IsAsciiDigit);
}
