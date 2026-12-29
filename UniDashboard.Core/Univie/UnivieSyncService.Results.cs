using UniDashboard.Core.Calendar;
using UniDashboard.Core.Uspace;

namespace UniDashboard.Core.Univie;

/// <summary>Turns u:space exam registrations and results into <see cref="ExamAttempt"/>s.</summary>
public partial class UnivieSyncService
{
    const string ResultsMarker = "exam_results_synced";

    int SyncAttempts(IReadOnlyList<ExamResultDto>? results, bool enrolmentsSeen, DateTimeOffset now)
    {
        var attempts = db.GetAttempts();
        var enrolments = db.GetEnrolments(activeOnly: false, includeSections: true);
        var exams = db.GetAllExams();
        var announce = db.GetSetting(ResultsMarker) is not null;
        var sent = 0;

        ExamAttempt Get(string number, DateOnly day, string enrolmentKey)
        {
            var a = attempts.FirstOrDefault(x => x.Day == day && number.Length > 0 && x.Number == number)
                    // Marked by hand before u:space told us the number.
                    ?? attempts.FirstOrDefault(x => x.Day == day && x.Number.Length == 0 && enrolmentKey.Length > 0 && x.EnrolmentKey == enrolmentKey);
            if (a is null) attempts.Add(a = new() { Day = day });
            if (number.Length > 0) a.Number = number;
            if (a.EnrolmentKey.Length == 0) a.EnrolmentKey = enrolmentKey;
            return a;
        }

        string EnrolmentFor(string number, string semester, string title, DateOnly day, string ufindId)
        {
            if (ExamAttempt.IsCourseNumber(number))
                return enrolments.Where(e => e.LvNr == number).OrderByDescending(e => e.Semester == semester).ThenByDescending(e => e.Semester).FirstOrDefault()?.Key ?? "";
            var sameDay = exams.Where(x => CalendarModel.DayOf(x.Exam.Begin) == day).ToList();
            var hit = sameDay.Where(x => ufindId.Length > 0 && x.Exam.ExtId.EndsWith(ufindId, StringComparison.Ordinal)).ToList();
            if (hit.Count == 0) hit = sameDay.Where(x => x.Exam.Title.Equals(title, StringComparison.OrdinalIgnoreCase)).ToList();
            return hit.Count > 0 ? hit[0].Enrolment.Key : "";
        }

        var seen = new HashSet<ExamAttempt>();
        foreach (var g in _regs.Where(r => r.Begin is not null).GroupBy(r => (r.LvNr, Day: CalendarModel.DayOf(r.Begin!.Value))))
        {
            var cancelled = g.All(r => r.Status.Contains("ABGEMELDET", StringComparison.OrdinalIgnoreCase));
            var r = g.First();
            var a = Get(g.Key.LvNr, g.Key.Day, EnrolmentFor(r.LvNr, r.Semester, r.Title, g.Key.Day, r.UfindId));
            if (a.Title.Length == 0) a.Title = r.Title;
            a.Auto = ExamAttempt.Derive(a.Grade, g.Any(x => x.NoShow), cancelled);
            seen.Add(a);
        }

        foreach (var r in results ?? [])
        {
            var day = CalendarModel.DayOf(r.Date);
            var a = Get(r.Number, day, EnrolmentFor(r.Number, r.Semester, r.Title, day, ""));
            var isNew = a.Grade != r.Grade && !string.IsNullOrWhiteSpace(r.Grade);
            a.Grade = r.Grade; a.Ects = r.Ects;
            if (a.Title.Length == 0) a.Title = r.Title;
            a.Auto = ExamAttempt.Derive(r.Grade, a.Auto == ExamOutcome.Missed, false);
            seen.Add(a);
            if (isNew && announce && settings.NotifyCourse(CourseKinds.ExamResult))
                sent += Send(new(Id(a.EnrolmentKey.Length > 0 ? a.EnrolmentKey : a.Number), CourseKinds.ExamResult, $"{a.Number}|{day:O}|{a.Grade}", a.Title,
                    $"Exam result from {day.ToString("d.M.yyyy", De)}: grade {a.Grade}", a.EnrolmentKey), now);
        }

        foreach (var a in seen) db.SaveAttempt(a);

        // A future registration u:space no longer lists was withdrawn: forget the empty attempt.
        if (enrolmentsSeen)
            foreach (var a in attempts.Where(a => a.Id > 0 && !seen.Contains(a) && a.Manual is null && a.Grade is null && a.Day > CalendarModel.DayOf(now)))
                db.DeleteAttempt(a.Id);

        if (results is not null) db.SetSetting(ResultsMarker, "1");
        return sent;
    }
}
