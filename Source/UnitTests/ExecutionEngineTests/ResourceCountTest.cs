using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Boogie;
using NUnit.Framework;
using VC;

namespace ExecutionEngineTests;

/// <summary>
/// An implementation's resource count is the sum of its splits' counts.  Each split reports an
/// <c>int</c>, but an implementation with hundreds of splits can pass <c>int.MaxValue</c>; the sum
/// is a <c>long</c>, and summing must neither throw nor wrap.
/// </summary>
[TestFixture]
public class ResourceCountTest
{
  private static VerificationRunResult Split(int vcNum, int resourceCount) =>
    new(vcNum, 0, DateTime.UtcNow, SolverOutcome.Valid, TimeSpan.Zero, 0, new List<Counterexample>(),
      new List<AssertCmd>(), Enumerable.Empty<TrackedNodeComponent>(), resourceCount, null, new List<Declaration>());

  [Test]
  public void TotalResourceCountPassesInt32MaxValue()
  {
    // 540 splits of 40 million each: 21.6 billion, about ten times int.MaxValue.
    var splits = Enumerable.Range(1, 540).Select(i => Split(i, 40_000_000)).ToList();
    Assert.AreEqual(21_600_000_000L, ImplementationRunResult.TotalResourceCount(splits));
  }

  [Test]
  public void TotalResourceCountOfMaximalSplits()
  {
    var splits = Enumerable.Range(1, 3).Select(i => Split(i, int.MaxValue)).ToList();
    Assert.AreEqual(3L * int.MaxValue, ImplementationRunResult.TotalResourceCount(splits));
  }

  [Test]
  public void TotalResourceCountOfNoSplitsIsZero()
  {
    Assert.AreEqual(0L, ImplementationRunResult.TotalResourceCount(new List<VerificationRunResult>()));
  }
}
