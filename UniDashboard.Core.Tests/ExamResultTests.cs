using System.Text.Json;
using UniDashboard.Core.Planning;
using UniDashboard.Core.Sync;
using UniDashboard.Core.Univie;
using UniDashboard.Core.Uspace;
using UniDashboard.Core.Ufind;

namespace UniDashboard.Core.Tests;

public class ExamResultTests
{
    const string Key = "010033-1-2020W";

    class Space : IEnrolmentSource
    {
        public List<ExamRegistrationDto> Regs { get; set; } = [];
        public List<ExamResultDto>? Results { get; set; } = [];
        public IReadOnlyList<ExamRegistrationDto> LastExamRegistrations => Regs;
        public IReadOnlyList<ExamResultDto>? LastExamResults => Results;
        public Task<List<EnrolmentDto>> GetEnrolmentsAsync(bool headless, CancellationToken ct = default) =>
            Task.FromResult<List<EnrolmentDto>>([new("010033", "1", "2020W", "Judentum", "VO", "ANGEMELDET", false, [], [], null, null, null, null, null, null)]);
    }

    class Find : ICourseInfoSource
    {
        public List<UfindExam> Exams = [];
        public string Version = "v1";
        public Task<UfindCourse?> GetCourseAsync(string lvNr, string semester, CancellationToken ct = default)
        {
            var g = new UfindGroup($"{lvNr}-1", "1", null, 0, false, null, null, null, [], [], [], [], [], [], [], Exams);
            return Task.FromResult<UfindCourse?>(new(lvNr, semester, Version, "T", "T", "VO", "Vorlesung", 3, 2, false, null, [], [g]));
        }
    }

    class Capture : INotifier
    {
        public List<PendingNotification> Sent { get; } = [];
        public void Send(PendingNotification n) => Sent.Add(n);
    }

    static DateTimeOffset At(int year, int month, int day, int h = 9) => new(new DateTime(year, month, day, h, 0, 0, DateTimeKind.Local));
    static UfindExam X(string ext, DateTimeOffset begin) => new(ext, ext, begin, begin.AddHours(1), "Exam", "Exam", null, [], null, null, null);
    static ExamRegistrationDto Reg(DateTimeOffset begin, string status = "ANGEMELDET", bool noShow = false) =>
        new("010033", "2020W", "999", begin, begin.AddHours(1), "HS 1", status, "{}", "e1", "Judentum", noShow);
    static ExamResultDto Result(DateTimeOffset date, string grade) => new("010033", "2020W", "Judentum", date, grade, 3);

    static (UnivieSyncService Svc, Space Space, Find Find, Capture Cap, Database Db) Make()
    {
        var db = new Database(Path.GetTempFileName());
        var space = new Space();
        var find = new Find { Exams = [X("e1", At(2020, 2, 1))] };
        var cap = new Capture();
        return (new UnivieSyncService(db, new AppSettings(db), space, find, cap, headless: true) { UfindRefresh = TimeSpan.Zero }, space, find, cap, db);
    }

    [Theory]
    [InlineData("1", ExamOutcome.Passed)]
    [InlineData("4", ExamOutcome.Passed)]
    [InlineData("5", ExamOutcome.Failed)]
    [InlineData("E", ExamOutcome.Pending)]
    public void Grades_decide_the_outcome(string grade, ExamOutcome expected) => Assert.Equal(expected, ExamAttempt.Derive(grade, false, false));

    [Fact]
    public async Task A_new_result_updates_the_registered_attempt_and_toasts_once()
    {
        var (svc, space, _, cap, db) = Make();
        space.Regs = [Reg(At(2020, 2, 1))];
        await svc.RunAsync();
        Assert.Equal(ExamOutcome.Pending, Assert.Single(db.GetAttempts()).Outcome);

        space.Results = [Result(At(2020, 2, 1, 0), "5")];
        await svc.RunAsync();
        await svc.RunAsync();
        var a = Assert.Single(db.GetAttempts());
        Assert.Equal(ExamOutcome.Failed, a.Outcome);
        Assert.Equal(Key, a.EnrolmentKey);
        Assert.Single(cap.Sent, n => n.Kind == CourseKinds.ExamResult);
    }

    [Fact]
    public async Task A_manual_mark_survives_syncs_and_a_failed_fetch_keeps_the_grade()
    {
        var (svc, space, _, _, db) = Make();
        space.Regs = [Reg(At(2020, 2, 1))];
        space.Results = [Result(At(2020, 2, 1, 0), "3")];
        await svc.RunAsync();
        db.MarkExam(db.GetAttempts()[0], ExamOutcome.Cancelled);

        space.Results = null;
        await svc.RunAsync();
        var a = Assert.Single(db.GetAttempts());
        Assert.Equal(("3", ExamOutcome.Passed, ExamOutcome.Cancelled), (a.Grade, a.Auto, a.Outcome));
    }

    [Fact]
    public async Task No_show_and_deregistration_are_recognised()
    {
        var (svc, space, _, _, db) = Make();
        space.Regs = [Reg(At(2020, 2, 1), noShow: true), Reg(At(2020, 3, 1), "ABGEMELDET")];
        await svc.RunAsync();
        Assert.Equal([ExamOutcome.Cancelled, ExamOutcome.Missed], db.GetAttempts().Select(a => a.Outcome));
    }

    [Fact]
    public async Task A_sat_exam_stays_when_ufind_drops_the_date()
    {
        var (svc, space, find, _, db) = Make();
        space.Regs = [Reg(At(2020, 2, 1))];
        await svc.RunAsync();
        find.Exams = []; find.Version = "v2"; space.Regs = [];
        await svc.RunAsync();
        await svc.RunAsync();
        Assert.Equal(ExamStatus.Active, Assert.Single(db.GetExams(Key)).Status);
        Assert.Single(db.GetAttempts());
    }

    // ---- planner

    static ExamRecord Ex(string ext, DateTimeOffset begin, bool registered = false) => new()
    {
        Key = "K|" + ext, EnrolmentKey = "K", ExtId = ext, Begin = begin, End = begin.AddHours(1), TimeKnown = true, Registered = registered,
    };

    static ExamAttempt Attempt(DateTimeOffset day, ExamOutcome outcome) => new() { EnrolmentKey = "K", Day = DateOnly.FromDateTime(day.DateTime), Auto = outcome };

    static PlanResult Plan(List<ExamRecord> options, params ExamAttempt[] attempts) =>
        ExamPlanner.Plan([new("K", "Course", options, attempts)], [], new PlanSettings(), At(2099, 1, 10));

    [Fact]
    public void Passed_courses_leave_the_plan() =>
        Assert.Empty(Plan([Ex("a", At(2099, 2, 1))], Attempt(At(2099, 1, 5), ExamOutcome.Passed)).Entries);

    [Theory]
    [InlineData(ExamOutcome.Failed)]
    [InlineData(ExamOutcome.Missed)]
    [InlineData(ExamOutcome.Cancelled)]
    public void Failed_missed_and_cancelled_courses_are_planned_again(ExamOutcome outcome)
    {
        var r = Plan([Ex("a", At(2099, 1, 5), registered: true), Ex("b", At(2099, 2, 1))], Attempt(At(2099, 1, 5), outcome));
        Assert.Equal("K|b", Assert.Single(r.Entries).Chosen!.Key);
    }

    [Fact]
    public void A_sat_exam_without_a_result_is_waited_for()
    {
        var e = Assert.Single(Plan([Ex("a", At(2099, 1, 5), registered: true), Ex("b", At(2099, 2, 1))]).Entries);
        Assert.Null(e.Chosen);
        Assert.StartsWith("Waiting for the result", e.UnplannedReason);
    }

    [Fact]
    public void Every_upcoming_registration_is_in_the_plan()
    {
        var r = Plan([Ex("a", At(2099, 2, 1), registered: true), Ex("b", At(2099, 3, 1), registered: true), Ex("c", At(2099, 4, 1))]);
        Assert.Equal(["K|a", "K|b"], r.Timeline.Select(e => e.Chosen!.Key));
    }

    // ---- parsing

    [Fact]
    public void Real_uspace_shapes_are_read()
    {
        using var regs = JsonDocument.Parse("""
            [{"anmeldungTyp":"PRUEFUNG","status":"ANGEMELDET","semesterKuerzel":"2099W","lehrveranstaltung":null,"nichtErschienen":false,
              "pruefung":{"extId":7,"datum":4070908800000,"lehrinhaltNummer":"01-9999","lehrinhaltTitel":"Theologie",
                "ufindLink":"https://ufind.univie.ac.at/de/exam.html?prueid=1000001&mod=1",
                "termine":[{"beginn":4070943900000,"ende":4070951100000,"raumName":"Hörsaal  6"}]}}]
            """);
        var r = Assert.Single(UspaceClient.ParseExamRegistrations(regs));
        Assert.Equal(("01-9999", "7", "1000001", "Theologie", "Hörsaal 6"), (r.LvNr, r.ExtId, r.UfindId, r.Title, r.Room));
        Assert.Equal(TimeSpan.FromHours(2), r.End - r.Begin);

        using var results = JsonDocument.Parse("""[{"nummer":"01-9999","semesterKuerzel":"2099W","titel":"Theologie","datum":4070908800000,"note":"2","ects":6}]""");
        var x = Assert.Single(UspaceClient.ParseExamResults(results));
        Assert.Equal(("01-9999", "2", (double?)6), (x.Number, x.Grade, x.Ects));
    }
}
