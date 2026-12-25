using System;
using System.Collections.Generic;
using System.Diagnostics.Contracts;
using System.Linq;
using System.IO;
using System.Threading;
using Microsoft.Boogie.VCExprAST;
using System.Diagnostics;
using System.Threading.Tasks;
using VC;

namespace Microsoft.Boogie
{
  enum CheckerStatus
  {
    Idle,
    Ready,
    Busy,
    Closed
  }


  /// <summary>
  /// Interface to the theorem prover specialized to Boogie.
  ///
  /// This class creates the appropriate background axioms.  There
  /// should be one instance per BoogiePL program.
  /// </summary>
  public sealed class Checker
  {
    [ContractInvariantMethod]
    void ObjectInvariant()
    {
      Contract.Invariant(gen != null);
      Contract.Invariant(thmProver != null);
    }

    private readonly VCExpressionGenerator gen;

    private ProverInterface thmProver;

    // state for the async interface
    private volatile SolverOutcome outcome;
    private volatile bool hasOutput;
    private volatile UnexpectedProverOutputException outputExn;
    public DateTime ProverStart { get; private set; }
    private readonly Stopwatch ProverStopwatch = new();
    private TimeSpan proverRunTime;
    private volatile ProverInterface.ErrorHandler handler;
    private volatile CheckerStatus status;
    public volatile Program Program;
    public readonly ProverOptions SolverOptions;

    public VCGenOptions Options => Pool.Options;
    public CheckerPool Pool { get; }

    public void GetReady()
    {
      Contract.Requires(IsIdle);

      lock (this)
      {
        startState = StartState.Pending;
        checkStart = Task.CompletedTask;
      }
      status = CheckerStatus.Ready;
    }

    private enum StartState
    {
      Pending, // BeginCheck has not handed the check to the prover yet
      Started, // ProverTask is, or is about to be, the check
      Abandoned // given up on while pending: the check never starts
    }

    // Both guarded by the lock on this.
    private StartState startState;
    // What WaitForStart was given: the task that generates the current check's VC and calls BeginCheck.
    private Task checkStart = Task.CompletedTask;

    /// <summary>
    /// Waits for <paramref name="start"/>, which calls <see cref="BeginCheck"/> on this checker, for
    /// at most <paramref name="timeout"/> seconds (0: no limit).  If the check has not started by
    /// then, because the solver is slow to answer or the VC takes long to generate, the check is
    /// given up on: it never starts, <see cref="ProverTask"/> is completed, and its outcome is
    /// <see cref="SolverOutcome.TimeOut"/>.  <paramref name="start"/> may go on using the checker
    /// until <see cref="GoBackToIdle()"/> has completed.
    /// See https://github.com/boogie-org/boogie/issues/1238.
    /// </summary>
    public Task WaitForStart(Task start, uint timeout, CancellationToken cancellationToken) =>
      WaitForStart(start, timeout, TimeProvider.System, cancellationToken);

    internal async Task WaitForStart(Task start, uint timeout, TimeProvider timeProvider, CancellationToken cancellationToken)
    {
      lock (this)
      {
        checkStart = start;
      }
      if (timeout == 0)
      {
        await start;
        return;
      }

      var waited = Stopwatch.StartNew();
      try
      {
        await start.WaitAsync(TimeSpan.FromSeconds(timeout), timeProvider, cancellationToken);
        return;
      }
      catch (TimeoutException)
      {
        lock (this)
        {
          if (TryAbandonStart())
          {
            outcome = SolverOutcome.TimeOut;
            outputExn = null;
            hasOutput = true;
            proverRunTime = waited.Elapsed;
            ProverStart = DateTime.UtcNow - proverRunTime;
            ProverTask = Task.CompletedTask;
            return;
          }
        }
      }

      // The check started, or its start failed, just as the time ran out.  A check that started has
      // the solver's own time limit.
      await start.WaitAsync(cancellationToken);
    }

    /// <summary>
    /// Keeps a check that has not started from starting.  Returns false if it has started, or if
    /// its start has ended.
    /// </summary>
    private bool TryAbandonStart()
    {
      lock (this)
      {
        if (startState == StartState.Pending && !checkStart.IsCompleted)
        {
          startState = StartState.Abandoned;
        }
        return startState == StartState.Abandoned;
      }
    }

    /// <summary>
    /// Waits until nothing uses the prover any more and it answers.  Returns false if it can't be
    /// used again.
    /// </summary>
    private async Task<bool> DrainProver()
    {
      // The start of a timed out or cancelled check may still be using the prover and its context.
      // WhenAny does not throw if the start failed: a failure is for whoever waited for it.
      await Task.WhenAny(checkStart);
      lock (this)
      {
        if (startState == StartState.Abandoned && checkStart.IsFaulted)
        {
          return false;
        }
      }
      await thmProver.GoBackToIdle();
      return true;
    }

    public Task GoBackToIdle() => GoBackToIdle(TimeProvider.System);

    internal async Task GoBackToIdle(TimeProvider timeProvider)
    {
      Contract.Requires(IsBusy);

      lock (this)
      {
        returningToIdle = true;
        status = CheckerStatus.Idle;
        TryAbandonStart();
      }
      try {
        // This is a hang safeguard, not a scheduling deadline. A healthy solver may
        // take longer than 100 ms to drain output even with no proof time limit.
        var timeout = Options.LegacySolverIdleTimeout
          ? TimeSpan.FromMilliseconds(100)
          : TimeSpan.FromSeconds(Options.SolverIdleTimeout);
        if (!await DrainProver().WaitAsync(timeout, timeProvider))
        {
          Pool.CheckerDied(this);
          Close();
          return;
        }
        lock (this)
        {
          if (pendingRelease != null && ReferenceEquals(Program, pendingRelease))
          {
            ReleaseContext();
          }
          pendingRelease = null;
          returningToIdle = false;
        }
        Pool.AddChecker(this);
      }
      catch (Exception e) when (e is TimeoutException ||
                               !Options.LegacySolverIdleTimeout &&
                               e is ProverDiedException or IOException or ObjectDisposedException) {
        Pool.CheckerDied(this);
        Close();
      }
    }

    public Task ProverTask { get; set; }

    public bool WillingToHandle(Program prog)
    {
      return status == CheckerStatus.Idle && (prog == null || Program == prog);
    }

    public VCExpressionGenerator VCExprGen
    {
      get
      {
        Contract.Ensures(Contract.Result<VCExpressionGenerator>() != null);
        return this.gen;
      }
    }

    public ProverInterface TheoremProver
    {
      get
      {
        Contract.Ensures(Contract.Result<ProverInterface>() != null);
        return this.thmProver;
      }
    }

    public Checker(CheckerPool pool, string /*?*/ logFilePath, bool appendLogFile)
    {
      Pool = pool;

      SolverOptions = Cce.NonNull(Pool.Options.TheProverFactory).BlankProverOptions(pool.Options);

      if (logFilePath != null)
      {
        SolverOptions.LogFilename = logFilePath;
        if (appendLogFile)
        {
          SolverOptions.AppendLogFile = appendLogFile;
        }
      }

      SolverOptions.Parse(Options.ProverOptions);

      var ctx = Pool.Options.TheProverFactory.NewProverContext(SolverOptions);

      SolverOptions.RandomSeed = Options.RandomSeed ?? 0;
      var prover = Pool.Options.TheProverFactory.SpawnProver(Pool.Options, SolverOptions, ctx);
      
      thmProver = prover;
      gen = prover.VCExprGen;
    }

    public void Target(Program prog, ProverContext ctx, Split split)
    {
      /* We should not traverse implementations other than the current one, because they might be in the process of being modified.
       */
      var usedTypes = UsedTypes.Collect(prog, split.Implementation, Options.CacheUsedTypes);
      lock (this)
      {
        pendingRelease = null;
        hasOutput = default;
        outcome = default;
        outputExn = default;
        handler = default;
        SolverOptions.UsedTypes = usedTypes;
        var seed = 1 < Options.RandomizeVcIterations ? split.NextRandom() : split.RandomSeed;
        List<Declaration> declarations;
        // TODO(wuestholz): Is this lock necessary?
        lock (prog.TopLevelDeclarations)
        {
          declarations = GetReorderedDeclarations(split.PrunedDeclarations, seed).ToList();
        }

        LastImplementation = split.Implementation;
        var key = Options.CacheBackground
          ? new ContextKey(prog, ctx, seed, usedTypes, declarations, split.Implementation.GetExtraSMTOptions().ToList())
          : null;
        if (key != null && key.Equals(contextKey))
        {
          SolverOptions.RandomSeed = seed;
          Program = prog;
          if (TheoremProver.TryRestartContext(gen))
          {
            Pool.CountRestart();
            return;
          }
        }

        Pool.CountSetup();
        contextKey = key;
        TheoremProver.FullReset(gen);
        ctx.Reset();
        SolverOptions.RandomSeed = seed;
        Setup(prog, ctx, declarations);
      }
    }

    /// <summary>
    /// If the checker is idle and was last set up for <paramref name="program"/>, forgets that
    /// program and drops its prover's context, so that neither stays reachable from the pool.
    /// Sends the solver nothing.  The checker's next target is then set up from its declarations,
    /// as it would be for any other program, so the solver receives the same commands.
    /// </summary>
    internal bool Release(Program program)
    {
      lock (this)
      {
        if (status == CheckerStatus.Closed || !ReferenceEquals(Program, program))
        {
          return false;
        }
        if (status != CheckerStatus.Idle || returningToIdle || pendingRelease != null)
        {
          // Still finishing its last check, or its prover is still draining it: released when it
          // is back in the pool, unless it is targeted at a program again first.
          pendingRelease = program;
          return true;
        }
        ReleaseContext();
        return true;
      }
    }

    private Program pendingRelease;

    internal bool IsBackInPool
    {
      get
      {
        lock (this)
        {
          return status != CheckerStatus.Busy && !returningToIdle;
        }
      }
    }

    // Between the end of a check and the checker's return to the pool, while the prover drains.
    private bool returningToIdle;

    private void ReleaseContext()
    {
      Program = null;
      contextKey = null;
      LastImplementation = null;
      handler = null;
      SolverOptions.UsedTypes = new List<Type>();
      thmProver.ReleaseContext();
    }

    /// <summary>The implementation of the split the checker was last targeted at.</summary>
    public Implementation LastImplementation { get; private set; }

    // The context the prover holds: what decides the commands that set it up and its background.
    private ContextKey contextKey;

    /// <summary>
    /// What decides the commands that set up a context and send its background: the program and the
    /// prover's context, the random seed (the solver's seed option and the names), the basic types of
    /// the type encoding, the declarations in the order they are declared, which pruning and hide and
    /// reveal decide, and the implementation's own SMT options.  The prover's options are the
    /// checker's, the same for every context.
    /// </summary>
    private sealed record ContextKey(Program Program, ProverContext Context, int Seed, List<Type> UsedTypes,
      List<Declaration> Declarations, List<KeyValuePair<string, string>> SmtOptions)
    {
      public bool Equals(ContextKey other) =>
        other != null && ReferenceEquals(Program, other.Program) && ReferenceEquals(Context, other.Context)
        && Seed == other.Seed
        && UsedTypes.Count == other.UsedTypes.Count && UsedTypes.Zip(other.UsedTypes).All(p => ReferenceEquals(p.First, p.Second))
        && Declarations.Count == other.Declarations.Count
        && Declarations.Zip(other.Declarations).All(p => ReferenceEquals(p.First, p.Second))
        && SmtOptions.SequenceEqual(other.SmtOptions);

      public override int GetHashCode() => HashCode.Combine(Seed, Declarations.Count);
    }

    private void SetTimeout(uint timeout)
    {
      TheoremProver.SetTimeout(Util.BoundedMultiply(timeout, 1000));
    }

    private void SetRlimit(uint rlimit)
    {
      TheoremProver.SetRlimit(rlimit);
    }
    
    /// <summary>
    /// Set up the context.
    /// </summary>
    private void Setup(Program program, ProverContext ctx, List<Declaration> reorderedDeclarations)
    {
      Program = program;
      // TODO(wuestholz): Is this lock necessary?
      lock (Program.TopLevelDeclarations)
      {
        foreach (var declaration in reorderedDeclarations) {
          Contract.Assert(declaration != null);
          if (declaration is TypeCtorDecl typeDecl)
          {
            ctx.DeclareType(typeDecl, null);
          }
          else if (declaration is Constant constDecl)
          {
            ctx.DeclareConstant(constDecl, constDecl.Unique, null);
          }
          else if (declaration is Function funDecl)
          {
            ctx.DeclareFunction(funDecl, null);
          }
          else if (declaration is Axiom axiomDecl)
          {
            ctx.AddAxiom(axiomDecl, null);
          }
          else if (declaration is GlobalVariable glVarDecl)
          {
            ctx.DeclareGlobalVariable(glVarDecl, null);
          }
        }
      }
    }

    private IEnumerable<Declaration> GetReorderedDeclarations(IEnumerable<Declaration> declarations, int randomSeed)
    {
      if (randomSeed == 0) {
        // By ordering the declarations based on their content and naming them based on order, the solver input stays constant under reordering and renaming.
        return Options.NormalizeDeclarationOrder
          ? declarations.OrderBy(d => Options.DeterministicLiteralHashes
            ? d.GetContentHash(true) : d.ContentHash)
          : declarations;
      }

      var copy = declarations.ToList();
      Util.Shuffle(new Random(randomSeed), copy);
      return copy;
    }

    /// <summary>
    /// Clean-up.
    /// </summary>
    public void Close()
    {
      thmProver.Close();
      status = CheckerStatus.Closed;
    }

    /// <summary>
    /// Push a Verification Condition as an Axiom
    /// (Required for Doomed Program Point detection)
    /// </summary>
    public void PushVCExpr(VCExpr vc)
    {
      Contract.Requires(vc != null);
      //thmProver.Context.AddAxiom(vc);
      thmProver.PushVCExpression(vc);
    }

    public bool IsBusy
    {
      get { return status == CheckerStatus.Busy; }
    }

    public bool IsReady
    {
      get { return status == CheckerStatus.Ready; }
    }

    public bool IsClosed
    {
      get { return status == CheckerStatus.Closed; }
    }

    public bool IsIdle
    {
      get { return status == CheckerStatus.Idle; }
    }

    public bool HasOutput
    {
      get { return hasOutput; }
    }

    /// <summary>
    /// Gets the amount of time that the prover spent working (and, when running
    /// with `vcsCores > 1`, restarting), not including initial startup costs.
    /// </summary>
    public TimeSpan ProverRunTime
    {
      get { return proverRunTime; }
    }

    public long GetProverResourceCount()
    {
      lock (this)
      {
        // The prover still has the count of an earlier check.
        if (startState == StartState.Abandoned)
        {
          return 0;
        }
      }
      return thmProver.GetRCount();
    }


    private async Task Check(string descriptiveName, VCExpr vc, CancellationToken cancellationToken) {
      try {
        outcome = await thmProver.Check(descriptiveName, vc, Cce.NonNull(handler), Options.ErrorLimit,
          cancellationToken);
      }
      catch (OperationCanceledException) {
        throw;
      }
      catch (UnexpectedProverOutputException e)
      {
        outputExn = e;
      }
      catch (ProverException) {
        throw;
      }
      catch (Exception e)
      {
        outputExn = new UnexpectedProverOutputException(e.ToString());
      }
      finally {
        ProverStopwatch.Stop();
      }

      switch (outcome)
      {
        case SolverOutcome.Valid:
          thmProver.LogComment("Valid");
          break;
        case SolverOutcome.Invalid:
          thmProver.LogComment("Invalid");
          break;
        case SolverOutcome.TimeOut:
          thmProver.LogComment("Timed out");
          break;
        case SolverOutcome.OutOfResource:
          thmProver.LogComment("Out of resource");
          break;
        case SolverOutcome.OutOfMemory:
          thmProver.LogComment("Out of memory");
          break;
        case SolverOutcome.Undetermined:
          thmProver.LogComment("Undetermined");
          break;
      }

      hasOutput = true;
      proverRunTime = ProverStopwatch.Elapsed;
    }

    public async Task BeginCheck(string descriptiveName, VCExpr vc, ProverInterface.ErrorHandler handler, uint timeout, uint rlimit, CancellationToken cancellationToken)
    {
      Contract.Requires(descriptiveName != null);
      Contract.Requires(vc != null);
      Contract.Requires(handler != null);
      Contract.Requires(IsReady);

      lock (this)
      {
        if (startState == StartState.Abandoned)
        {
          return;
        }
        status = CheckerStatus.Busy;
        hasOutput = false;
        outputExn = null;
        this.handler = handler;
      }

      await thmProver.Reset(gen);
      lock (this)
      {
        if (startState == StartState.Abandoned)
        {
          return;
        }
        startState = StartState.Started;
      }
      SetTimeout(timeout);
      SetRlimit(rlimit);

      ProverStart = DateTime.UtcNow;
      ProverStopwatch.Restart();
      ProverTask = Check(descriptiveName, vc, cancellationToken);
    }

    public SolverOutcome ReadOutcome()
    {
      Contract.Requires(IsBusy);
      Contract.Requires(HasOutput);
      Contract.EnsuresOnThrow<UnexpectedProverOutputException>(true);

      hasOutput = false;

      if (outputExn != null)
      {
        throw outputExn;
      }

      return outcome;
    }
  }

  // -----------------------------------------------------------------------------------------------
  // -----------------------------------------------------------------------------------------------
  // -----------------------------------------------------------------------------------------------

  public class ProverInterfaceContracts : ProverInterface
  {
    public override ProverContext Context
    {
      get
      {
        Contract.Ensures(Contract.Result<ProverContext>() != null);

        throw new NotImplementedException();
      }
    }

    public override VCExpressionGenerator VCExprGen
    {
      get
      {
        Contract.Ensures(Contract.Result<VCExpressionGenerator>() != null);

        throw new NotImplementedException();
      }
    }

    public override Task GoBackToIdle()
    {
      throw new NotImplementedException();
    }

    public override Task<SolverOutcome> Check(string descriptiveName, VCExpr vc, ErrorHandler handler, int errorLimit,
      CancellationToken cancellationToken) {
      throw new NotImplementedException();
    }

    public override Task Reset(VCExpressionGenerator gen)
    {
      throw new NotImplementedException();
    }

    public override void FullReset(VCExpressionGenerator gen)
    {
      throw new NotImplementedException();
    }
  }
}
