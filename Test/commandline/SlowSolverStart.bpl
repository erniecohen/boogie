// In batch mode the solver starts within the check, so there is nothing to wait for.
// UNSUPPORTED: batch_mode
// REQUIRES: posix
// The solver takes 4 s to start and the first check has 1 s: that check times out, and the others
// go on with the same solver.  With a solver that starts at once the program has only its error.
// RUN: %boogie /vcsCores:1 "/proverOpt:PROVER_PATH=%S/slow-solver.sh" "%s" > "%t.slow"
// RUN: %diff "%s.slow.expect" "%t.slow"
// RUN: %boogie /vcsCores:1 /verifyAsTasks "/proverOpt:PROVER_PATH=%S/slow-solver.sh" "%s" > "%t.tasks"
// RUN: %diff "%s.slow.expect" "%t.tasks"
// RUN: %boogie /vcsCores:1 "%s" > "%t.normal"
// RUN: %diff "%s.normal.expect" "%t.normal"

procedure {:timeLimit 1} Slow(x: int)
{
  assert x == x;
  assert x < x + 1;
}

procedure Wrong(x: int)
{
  assert x > 0;
}

procedure Right(x: int)
{
  assert x + 1 > x;
}
