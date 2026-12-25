using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Boogie;
using NUnit.Framework;

namespace ExecutionEngineTests;

/// <summary>
/// What happens to the threads and tasks of a scheduler that is disposed.
/// See https://github.com/erniecohen/dafny/issues/881.
/// </summary>
[TestFixture]
public class SchedulerDisposeTest
{
  private static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);

  private static void WaitUntilBlocked(Thread thread)
  {
    Assert.IsTrue(SpinWait.SpinUntil(() => thread.ThreadState.HasFlag(ThreadState.WaitSleepJoin), Limit));
  }

  /// <summary>Returns the threads of a scheduler, by keeping each of them busy until all have a task.</summary>
  private static Thread[] ThreadsOf(TaskScheduler scheduler)
  {
    var count = scheduler.MaximumConcurrencyLevel;
    using var allBusy = new Barrier(count);
    var factory = new TaskFactory(scheduler);
    var tasks = Enumerable.Range(0, count).Select(_ => factory.StartNew(() => {
      Assert.IsTrue(allBusy.SignalAndWait(Limit));
      return Thread.CurrentThread;
    })).ToArray();
    var threads = Task.WhenAll(tasks).GetAwaiter().GetResult();
    Assert.AreEqual(count, threads.Distinct().Count());
    return threads;
  }

  [Test]
  public async Task TaskThatWaitsForALockWhenItsSchedulerIsDisposedCompletes()
  {
    var scheduler = CustomStackSizePoolTaskScheduler.Create(ExecutionEngine.StackSize, 1);
    var thread = ThreadsOf(scheduler).Single();
    var gate = new object();
    using var started = new ManualResetEventSlim();
    Task<int> task;
    lock (gate) {
      task = new TaskFactory(scheduler).StartNew(() => {
        started.Set();
        lock (gate) {
          return 881;
        }
      });
      Assert.IsTrue(started.Wait(Limit));
      WaitUntilBlocked(thread);
      scheduler.Dispose();
      // The thread still waits for the lock: disposing its scheduler did not wake it.
      Assert.IsFalse(thread.Join(TimeSpan.FromMilliseconds(200)));
      Assert.IsFalse(task.IsCompleted);
    }
    Assert.AreEqual(881, await task.WaitAsync(Limit));
    Assert.IsTrue(thread.Join(Limit));
  }

  [Test]
  public void IdleThreadsEndWhenTheirSchedulerIsDisposed()
  {
    var scheduler = CustomStackSizePoolTaskScheduler.Create(ExecutionEngine.StackSize, 4);
    var threads = ThreadsOf(scheduler);
    foreach (var thread in threads) {
      WaitUntilBlocked(thread);
    }
    scheduler.Dispose();
    foreach (var thread in threads) {
      Assert.IsTrue(thread.Join(Limit));
    }
  }

  [Test]
  public void QueuedTaskDoesNotRunAfterItsSchedulerIsDisposed()
  {
    var scheduler = CustomStackSizePoolTaskScheduler.Create(ExecutionEngine.StackSize, 1);
    var thread = ThreadsOf(scheduler).Single();
    var factory = new TaskFactory(scheduler);
    using var started = new ManualResetEventSlim();
    using var release = new ManualResetEvent(false);
    factory.StartNew(() => {
      started.Set();
      release.WaitOne();
    });
    Assert.IsTrue(started.Wait(Limit));
    var queuedBefore = factory.StartNew(() => { });
    scheduler.Dispose();
    var queuedAfter = factory.StartNew(() => { });
    release.Set();
    Assert.IsTrue(thread.Join(Limit));
    // Nothing completes or cancels these tasks, so whoever disposes a scheduler must not wait for them.
    Assert.AreEqual(TaskStatus.WaitingToRun, queuedBefore.Status);
    Assert.AreEqual(TaskStatus.WaitingToRun, queuedAfter.Status);
  }

  [Test]
  public void ManyEnginesLeaveNoThreads()
  {
    var options = new CommandLineOptions(TextWriter.Null, new ConsolePrinter()) { VcsCores = 4 };
    var threads = new List<Thread>();
    for (var i = 0; i < 100; i++) {
      using var engine = ExecutionEngine.CreateWithoutSharedCache(options);
      threads.AddRange(ThreadsOf(engine.LargeThreadTaskFactory.Scheduler));
    }
    Assert.AreEqual(400, threads.Distinct().Count());
    foreach (var thread in threads) {
      Assert.IsTrue(thread.Join(Limit));
    }
  }
}
