using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Threading.Tasks;
using System.Xml.Linq;
using Microsoft.Boogie.SMTLib;
using Microsoft.Boogie;
using NUnit.Framework;
using VC;

namespace ExecutionEngineTests;

/// <summary>
/// An implementation's resource count is the sum of its splits' counts.  Individual splits and their totals use <c>long</c>; neither parsing nor
/// aggregation may narrow counts above <c>int.MaxValue</c>.
/// </summary>
[TestFixture]
public class ResourceCountTest
{
  private static VerificationRunResult Split(int vcNum, long resourceCount) =>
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
  // Exercise both actual aggregation paths without spending billions of solver resources.
  // The fake transport changes only the reported statistic, never the input program.
  private sealed class ResourceSolver : UnsatSolver
  {
    private readonly long count;
    public ResourceSolver(long count) { this.count = count; }
    public override void Send(string command)
    {
      if (command == "(get-info :rlimit)")
      {
        responses.Enqueue(new SExpr(":rlimit", new SExpr(count.ToString())));
      }
      else
      {
        base.Send(command);
      }
    }
  }

  [TestCase(false, 123)]
  [TestCase(true, 123)]
  [TestCase(false, int.MaxValue)]
  [TestCase(true, int.MaxValue)]
  [TestCase(false, 6_442_450_941L)]
  [TestCase(true, 6_442_450_941L)]
  [TestCase(false, 6_442_450_941L, true)]
  [TestCase(true, 6_442_450_941L, true)]
  [TestCase(false, 6_442_450_941L, false, true)]
  public async Task BothPipelinesReportTheFullTotal(bool tasks, long perSplit, bool batchMode = false, bool smoke = false)
  {
    var directory = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
    Directory.CreateDirectory(directory);
    var xmlFile = Path.Combine(directory, "results.xml");
    var options = CommandLineOptions.FromArguments(TextWriter.Null, "/trace", "/errorTrace:0");
    options.VerifyAsTasks = tasks;
    options.SoundnessSmokeTest = smoke;
    options.ProverOptions.Add($"BATCH_MODE={batchMode}");
    options.VcsCores = 1;
    options.VcsSplitOnEveryAssert = true;
    options.CreateSolver = (_, _) => new ResourceSolver(perSplit);
    options.XmlSink = new XmlSink(options, xmlFile);
    Assert.IsNull(options.XmlSink.Open());
    try
    {
      Assert.AreEqual(0, Parser.Parse(@"
procedure P(x: int) {
  assert x == x;
  assert x + 0 == x;
}", "resources.bpl", out var program));
      using var engine = ExecutionEngine.CreateWithoutSharedCache(options);
      var output = new StringWriter();
      Assert.IsTrue(await engine.ProcessProgram(output, program, "resources.bpl"));
      options.XmlSink.Close();
      var method = XDocument.Load(xmlFile).Root!.Element("method")!;
      var batches = method.Elements("assertionBatch").ToList();
      Assert.AreEqual(2, batches.Count, "The test must exercise aggregation, not a single batch");
      foreach (var batch in batches)
      {
        Assert.AreEqual(perSplit.ToString(), batch.Element("conclusion")!.Attribute("resourceCount")!.Value);
      }
      var expected = 2L * perSplit;
      Assert.AreEqual(expected.ToString(), method.Element("conclusion")!.Attribute("resourceCount")!.Value);
      StringAssert.Contains($"solver resource count: {expected},", output.ToString());
      StringAssert.Contains("1 verified, 0 errors", output.ToString());
      if (smoke) {
        StringAssert.Contains($"resource count: {perSplit}] OOPS", output.ToString());
      }
    }
    finally
    {
      options.XmlSink.Close();
      Directory.Delete(directory, true);
    }
  }
}
