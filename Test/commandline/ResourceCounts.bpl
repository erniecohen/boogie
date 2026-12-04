// RUN: %boogie -errorTrace:0 "%s" > "%t"
// RUN: %boogie -errorTrace:0 -verifyAsTasks "%s" >> "%t"
// RUN: %OutputCheck "%s" --file-to-check="%t"

// Real-solver controls complement synthetic large-statistic unit tests.
procedure Positive(x: int) { assert x + 0 == x; }
procedure Negative(x: int) { assert x > 0; }
procedure Vacuity(x: int) {
  assert {:split_here} x + 0 == x;
  assert false;
}

// CHECK: Error: this assertion could not be proved
// CHECK: Error: this assertion could not be proved
// CHECK-L: Boogie program verifier finished with 1 verified, 2 errors
// CHECK: Error: this assertion could not be proved
// CHECK: Error: this assertion could not be proved
// CHECK-L: Boogie program verifier finished with 1 verified, 2 errors
