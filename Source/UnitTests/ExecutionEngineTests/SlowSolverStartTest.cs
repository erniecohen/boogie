using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reactive.Linq;
using System.Reactive.Threading.Tasks;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Boogie;
using Microsoft.Boogie.SMTLib;
using Microsoft.Boogie.VCExprAST;
using NUnit.Framework;
using VC;

namespace ExecutionEngineTests;

/// <summary>
/// A check that the solver does not accept within the time limit is an ordinary timeout.  The solver
/// answers when a test lets it, and it answers "unsat" to every check, so a check that starts after it
/// was given up on would show up as verified.
/// </summary>
[TestFixture]
public class SlowSolverStartTest {
  private static readonly TimeSpan SafetyTimeout = TimeSpan.FromSeconds(60);

  private sealed class SlowSolver : UnsatSolver {
    public readonly TaskCompletionSource Answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public readonly List<string> Commands = new();
    public volatile bool Hold;
    public volatile bool Closed;
    public override Task PingPong() => Hold ? Answer.Task : Task.CompletedTask;
    public override void Close() { Closed = true; }
    public override void Send(string command) {
      lock (Commands) { Commands.Add(command); }
      if (command == "(get-info :rlimit)") {
        responses.Enqueue(new SExpr(":rlimit", new SExpr("123")));
        return;
      }
      base.Send(command);
    }
    public int Checks { get { lock (Commands) { return Commands.Count(c => c == "(check-sat)"); } } }
    public void LetGo() { Hold = false; Answer.TrySetResult(); }
  }

  private sealed class Handler : ProverInterface.ErrorHandler {
    public Handler(SMTLibOptions options) : base(options) { }
  }

  private sealed class Setup : IDisposable {
    public readonly CommandLineOptions Options;
    public readonly CheckerPool Pool;
    public readonly SlowSolver First = new();
    public readonly IdleHandshakeTest.Clock Clock = new();
    public int Created;

    public Setup(params string[] arguments) {
      Options = CommandLineOptions.FromArguments(TextWriter.Null, arguments);
      Options.VcsCores = 1;
      Options.CreateSolver = (_, _) => ++Created == 1 ? First : new SlowSolver();
      Pool = new CheckerPool(Options);
    }

    public Task<Checker> FindChecker() =>
      Pool.FindCheckerFor(null, null, CancellationToken.None).WaitAsync(SafetyTimeout);

    public Task Begin(Checker checker, CancellationToken token = default) =>
      checker.BeginCheck("slow-start", VCExpressionGenerator.True, new Handler(Options), 7, 0, token);

    /// <summary>A checker whose check waits for the solver.</summary>
    public async Task<(Checker Checker, Task Start, Task Wait)> Waiting(CancellationToken token = default) {
      var checker = await FindChecker();
      First.Hold = true;
      var start = Begin(checker, token);
      Assert.False(start.IsCompleted);
      return (checker, start, checker.WaitForStart(start, 7, Clock, token));
    }

    /// <summary>The pool hands out a checker whose checks work.</summary>
    public async Task<Checker> AssertPoolWorks() {
      var checker = await FindChecker();
      var start = Begin(checker);
      await checker.WaitForStart(start, 7, CancellationToken.None);
      await checker.ProverTask.WaitAsync(SafetyTimeout);
      Assert.AreEqual(SolverOutcome.Valid, checker.ReadOutcome());
      Assert.AreEqual(123, checker.GetProverResourceCount());
      await checker.GoBackToIdle().WaitAsync(SafetyTimeout);
      return checker;
    }

    public void Dispose() {
      First.LetGo();
      Pool.Dispose();
    }
  }

  [Test]
  public async Task ACheckThatDoesNotStartInTimeTimesOutAndNeverStarts() {
    using var setup = new Setup();
    // The checker has the outcome of an earlier, valid check.
    var earlier = await setup.AssertPoolWorks();
    Assert.AreEqual(1, setup.First.Checks);

    var (checker, start, wait) = await setup.Waiting();
    Assert.AreSame(earlier, checker);
    setup.Clock.Advance(TimeSpan.FromSeconds(6));
    Assert.False(wait.IsCompleted);
    setup.Clock.Advance(TimeSpan.FromSeconds(1));
    await wait.WaitAsync(SafetyTimeout);
    Assert.True(checker.ProverTask.IsCompletedSuccessfully);
    Assert.True(checker.HasOutput);
    Assert.AreEqual(0, checker.GetProverResourceCount());
    Assert.AreEqual(SolverOutcome.TimeOut, checker.ReadOutcome());

    // The checker isn't handed out again until its solver has answered.
    var idle = checker.GoBackToIdle();
    var queued = setup.FindChecker();
    Assert.False(idle.IsCompleted);
    Assert.False(queued.IsCompleted);
    setup.First.LetGo();
    await idle.WaitAsync(SafetyTimeout);
    Assert.True(start.IsCompletedSuccessfully);
    Assert.AreEqual(1, setup.First.Checks, "the check given up on must not reach the solver");
    Assert.AreSame(checker, await queued);
    await checker.GoBackToIdle();
    Assert.AreSame(checker, await setup.AssertPoolWorks());
    Assert.AreEqual(1, setup.Created);
    Assert.False(setup.First.Closed);
  }

  [Test]
  public async Task ACheckGivenUpOnWhileItsVcIsGeneratedNeverStarts() {
    using var setup = new Setup();
    var checker = await setup.FindChecker();
    var generated = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    async Task GenerateAndBegin() {
      await generated.Task;
      await setup.Begin(checker);
    }
    var start = GenerateAndBegin();
    var wait = checker.WaitForStart(start, 7, setup.Clock, CancellationToken.None);
    setup.Clock.Advance(TimeSpan.FromSeconds(7));
    await wait.WaitAsync(SafetyTimeout);
    Assert.AreEqual(SolverOutcome.TimeOut, checker.ReadOutcome());
    var idle = checker.GoBackToIdle();
    Assert.False(idle.IsCompleted, "the VC generation still uses the checker's context");
    var commands = setup.First.Commands.Count;
    generated.SetResult();
    await idle.WaitAsync(SafetyTimeout);
    Assert.AreEqual(commands, setup.First.Commands.Count);
    Assert.AreSame(checker, await setup.AssertPoolWorks());
  }

  [Test]
  public async Task ACheckThatHasStartedIsNotGivenUpOn() {
    using var setup = new Setup();
    var checker = await setup.FindChecker();
    var returned = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    async Task BeginAndLinger() {
      await setup.Begin(checker);
      await returned.Task;
    }
    var wait = checker.WaitForStart(BeginAndLinger(), 7, setup.Clock, CancellationToken.None);
    setup.Clock.Advance(TimeSpan.FromSeconds(7));
    Assert.False(wait.Wait(TimeSpan.FromMilliseconds(200)));
    returned.SetResult();
    await wait.WaitAsync(SafetyTimeout);
    await checker.ProverTask.WaitAsync(SafetyTimeout);
    Assert.AreEqual(SolverOutcome.Valid, checker.ReadOutcome());
    await checker.GoBackToIdle();
  }

  // The second failure is what WaitForStart sees if a start fails just as its time runs out.
  [TestCase(typeof(IOException))]
  [TestCase(typeof(TimeoutException))]
  public async Task AFailureToStartIsNotATimeout(System.Type failure) {
    using var setup = new Setup();
    var checker = await setup.FindChecker();
    var start = Task.FromException((Exception) Activator.CreateInstance(failure)!);
    Assert.ThrowsAsync(failure, () => checker.WaitForStart(start, 7, setup.Clock, CancellationToken.None));
    await checker.GoBackToIdle();
    await setup.AssertPoolWorks();
  }

  [Test]
  public async Task ACancelledStartNeverStartsAndHoldsTheChecker() {
    using var setup = new Setup();
    using var cancellation = new CancellationTokenSource();
    var (checker, _, wait) = await setup.Waiting(cancellation.Token);
    cancellation.Cancel();
    Assert.CatchAsync<OperationCanceledException>(() => wait.WaitAsync(SafetyTimeout));
    var idle = checker.GoBackToIdle();
    Assert.False(idle.IsCompleted);
    setup.First.LetGo();
    await idle.WaitAsync(SafetyTimeout);
    Assert.AreEqual(0, setup.First.Checks);
    Assert.AreSame(checker, await setup.AssertPoolWorks());
  }

  // The solver never answers: it is closed at the idle safety bound, and dies.
  [TestCase]
  [TestCase("/legacySolverIdleTimeout:1")]
  public async Task ASolverThatNeverAnswersIsClosedAndReplacedOnce(params string[] arguments) {
    using var setup = new Setup(arguments);
    var (checker, start, wait) = await setup.Waiting();
    setup.Clock.Advance(TimeSpan.FromSeconds(7));
    await wait.WaitAsync(SafetyTimeout);
    Assert.AreEqual(SolverOutcome.TimeOut, checker.ReadOutcome());
    var clock = new IdleHandshakeTest.Clock();
    var idle = checker.GoBackToIdle(clock);
    clock.Advance(TimeSpan.FromSeconds(300));
    await idle.WaitAsync(SafetyTimeout);
    Assert.True(checker.IsClosed);
    Assert.True(setup.First.Closed);

    // The Reset that still waits takes the end of the solver for a crash.
    setup.First.Answer.SetException(new ProverDiedException());
    Assert.CatchAsync<ProverDiedException>(() => start.WaitAsync(SafetyTimeout));
    Assert.AreEqual(1, setup.Created, "nothing would close a solver made for a closed checker");
    Assert.AreNotSame(checker, await setup.AssertPoolWorks());
    Assert.AreEqual(2, setup.Created);
  }

  [Test]
  public async Task ASolverThatNeverAnswersIsClosedAfterThePoolIsDisposed() {
    using var setup = new Setup();
    var (checker, _, wait) = await setup.Waiting();
    setup.Clock.Advance(TimeSpan.FromSeconds(7));
    await wait.WaitAsync(SafetyTimeout);
    var clock = new IdleHandshakeTest.Clock();
    var idle = checker.GoBackToIdle(clock);
    setup.Pool.Dispose();
    clock.Advance(TimeSpan.FromSeconds(300));
    await idle.WaitAsync(SafetyTimeout);
    Assert.True(setup.First.Closed);
  }

  [Test]
  public async Task AStartThatFailsAfterItsTimeoutRetiresTheChecker() {
    using var setup = new Setup();
    var (checker, _, wait) = await setup.Waiting();
    setup.Clock.Advance(TimeSpan.FromSeconds(7));
    await wait.WaitAsync(SafetyTimeout);
    var idle = checker.GoBackToIdle();
    setup.First.Hold = false;
    setup.First.Answer.SetException(new IOException("broken pipe"));
    await idle.WaitAsync(SafetyTimeout);
    Assert.True(checker.IsClosed);
    Assert.True(setup.First.Closed);
    Assert.AreNotSame(checker, await setup.AssertPoolWorks());
  }

  // P has two assertions, since the pipeline of the command line reports a timeout of a check with one
  // assertion as an error at that assertion.
  private const string TwoProcedures = @"
procedure P(x: int) { assert x == x; assert x < x + 1; }
procedure Q(x: int) { assert x + 1 > x; }
";

  private static Program Parse(CommandLineOptions options) {
    Assert.AreEqual(0, Parser.Parse(TwoProcedures, "slow.bpl", out var program));
    return program;
  }

  /// <summary>The tasks that Dafny uses: the solver answers once the first result is there.</summary>
  [Test]
  public async Task ATaskWhoseCheckDoesNotStartInTimeTimesOutAndTheNextOneVerifies() {
    var options = CommandLineOptions.FromArguments(TextWriter.Null, "/timeLimit:1", "/vcsCores:1");
    var solver = new SlowSolver { Hold = true };
    var created = 0;
    options.CreateSolver = (_, _) => { created++; return solver; };
    using var engine = ExecutionEngine.CreateWithoutSharedCache(options);
    try {
      var tasks = await engine.GetVerificationTasks(Parse(options));
      Assert.AreEqual(2, tasks.Count);
      var first = await tasks[0].TryRun()!.OfType<Completed>().FirstAsync().ToTask().WaitAsync(SafetyTimeout);
      Assert.AreEqual(SolverOutcome.TimeOut, first.Result.Outcome);
      Assert.AreEqual(0, first.Result.ResourceCount);
      Assert.AreEqual(0, first.Result.CounterExamples.Count);
      Assert.LessOrEqual(TimeSpan.FromSeconds(0.9), first.Result.RunTime);
      solver.LetGo();
      var second = await tasks[1].TryRun()!.OfType<Completed>().FirstAsync().ToTask().WaitAsync(SafetyTimeout);
      Assert.AreEqual(SolverOutcome.Valid, second.Result.Outcome);
      Assert.AreEqual(1, solver.Checks);
      Assert.AreEqual(1, created);
    } finally {
      solver.LetGo();
    }
  }

  private sealed class Collector : VerificationResultCollector {
    private readonly SlowSolver solver;
    public readonly List<string> Timeouts = new();
    public Collector(VCGenOptions options, SlowSolver solver) : base(options) { this.solver = solver; }
    public override void OnTimeout(string reason) { Timeouts.Add(reason); }
    public override void OnVCResult(VerificationRunResult result) {
      base.OnVCResult(result);
      solver.LetGo();
    }
  }

  /// <summary>The pipeline of the command line: the solver answers once the first result is there.</summary>
  [Test]
  public async Task AnImplementationWhoseCheckDoesNotStartInTimeTimesOutAndTheNextOneVerifies() {
    var options = CommandLineOptions.FromArguments(TextWriter.Null, "/timeLimit:1", "/vcsCores:1");
    var solver = new SlowSolver { Hold = true };
    options.CreateSolver = (_, _) => solver;
    var pool = new CheckerPool(options);
    try {
      var program = Parse(options);
      Assert.AreEqual(0, program.Resolve(options));
      Assert.AreEqual(0, program.Typecheck(options));
      var generator = new VerificationConditionGenerator(program, pool);
      var implementations = program.Implementations.ToList();
      async Task<(VcOutcome, Collector)> Verify(Implementation implementation) {
        var collector = new Collector(options, solver);
        var outcome = await generator.VerifyImplementation(new ImplementationRun(implementation, TextWriter.Null),
          collector, CancellationToken.None).WaitAsync(SafetyTimeout);
        return (outcome, collector);
      }

      var (first, firstResults) = await Verify(implementations[0]);
      Assert.AreEqual(VcOutcome.TimedOut, first);
      Assert.AreEqual(SolverOutcome.TimeOut, firstResults.VcResults.Single().Outcome);
      Assert.AreEqual(1, firstResults.Timeouts.Count);
      Assert.AreEqual(0, solver.Checks);
      var (second, secondResults) = await Verify(implementations[1]);
      Assert.AreEqual(VcOutcome.Correct, second);
      Assert.AreEqual(SolverOutcome.Valid, secondResults.VcResults.Single().Outcome);
      Assert.AreEqual(1, solver.Checks);
    } finally {
      solver.LetGo();
      pool.Dispose();
    }
  }
}
