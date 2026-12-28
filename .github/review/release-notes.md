Boogie 3.5.5 with a fix for [#1168](https://github.com/boogie-org/boogie/issues/1168), a
soundness issue: under `/typeEncoding:a`, the arguments type encoding, Boogie emitted a reverse
cast `forall x: U :: B_2_U(U_2_B(x)) == x` for each built-in type `B`.  For `bool` it says that
the sort `U` has at most two elements, while the left inverse for `int` makes `U` infinite, so
the axioms had no model, and a solver could prove `false` from them.

The fix changes `/typeEncoding:a` only.  It emits no reverse casts; it no longer retypes a
quantifier's `int` or `bool` variable to `U` for the sake of its triggers, which was sound only
under the reverse casts; and it passes a value of a built-in type to a `U` parameter as a cast,
also when the value is the result of a polymorphic function or a map select.  It adds no axiom.
The predicates and monomorphic encodings are unchanged.

A program that relied on the reverse casts may now fail to verify, or take a different amount
of solver work.  Dafny 4.11.0 selects this encoding.  Built against this fix and run over 1,069
programs of Dafny's own test suite at a resource limit of 16,000,000, it changed the outcome of
10: in 5 a proof now finishes within the limit that did not, and in 5 one stops finishing.  No
program gained an error.

The new opt-in `/deterministicLiteralHashes:1` makes numeric and rounding-mode literal content hashes
independent of per-process runtime hash seeds when normalizing declaration order.
The default remains unchanged. Enabling the option may change solver resource counts
and outcomes at a resource limit. See `REVIEW.md` for scope and regression coverage.

The printer now keeps the parentheses that the parser needs to rebuild the same tree.  It
printed `a && (b && c)` as `a && b && c`, which parses as `(a && b) && c`, and
`2 * (3 div 2)` as `2 * 3 div 2`, which means `(2 * 3) div 2`: the right operand of `+`, `*`,
`&&`, `||` and `<==>`, and the left operand of `**`, lost its parentheses when it had the same
binding power.  Printed programs (`/print`) change; a program verified without being printed is
sent to the solver unchanged.

The printer now writes `hideable` before a hideable axiom.  It dropped the keyword, so in a printed
program `hide` pruned nothing, and a printed program could verify an assertion that the original
does not.  Programs without hideable axioms print as before.

The new opt-in `/printDefinitionAxiomsInPlace` prints each axiom once, at its own position, instead
of in the uses clause of each function or constant that owns it, and names the owners in the
attributes `{:definition_of_function "f"}`, `{:used_by_function "f", ...}` and
`{:used_by_constant "c", ...}`, which resolution attaches the axiom to.  A printed program then
parses into the declarations that were printed, in the same order, with the same owners, where
uses clauses copied an axiom with two owners and moved definition axioms.  Without the option,
printing is unchanged apart from `hideable`.  See `REVIEW.md`.

The printer now writes the attributes of an if command, after `if` and after `else if`, and of an
assignment, after `:=`, where the parser reads them.  It dropped them, so a printed program lost
marks such as `{:allow_path_isolation}`, at which `{:isolate "paths"}` splits, and an assignment's
`{:id}`.  Commands without attributes print as before.

The new opt-in `/verifyAsTasks` makes the command line verify through
`ExecutionEngine.GetVerificationTasks`, the interface through which a front end such as Dafny
verifies a program, so that a program gets the same preparation, splits and solver queries as
there.  The command line's own pipeline prunes implementations during type checking, before blocks
are coalesced, and so can merge blocks that the task pipeline keeps apart.  Programs with CIVL
declarations are not supported.

The new opt-in `/structuralLiterals` folds the negated literal guards that desugaring assumes, and
lets passification keep an incarnation at a join when the predecessors hold equal literals or the
same variable, by value rather than by object.  With it, a program built in memory and the same
program printed and parsed get the same queries.  See `REVIEW.md`.

A prover that took a `Reset` after a `FullReset` sent the solver the background of the first
context it had set up, not of the current one: `FullReset` kept the cached background.  The
command line reaches this when an implementation has several splits, and Z3 could stop with
`unknown constant`, or get an axiom that the current context hides.  Dafny's task pipeline
targets the prover for every split and is not affected.  See `REVIEW.md`.

The new opt-in `/cacheUsedTypes` collects the basic types of a split's type encoding from a cache
of each declaration's types, instead of visiting the whole program for every split, and the new
opt-in `/lockFreeExpansion` expands `{:inline}` functions without a lock that made provers wait
for each other.  Neither changes what the solver gets.  See `REVIEW.md`.

- Under `/typeEncoding:a`, restrict same-index read-over-write for native-result
  maps to canonical stored payloads. This removes the known contradiction with
  decoded Boolean-map extensionality. The hidden `/legacyNoncanonicalMapPayloads:1`
  option restores the inconsistent row for comparison only.

After a proof, a pooled solver's checker no longer goes back to idle under a 100 ms deadline.
A healthy solver whose idle handshake took longer was retired, so which physical solver ran
which task depended on machine load, and with it the resource counts of later tasks
([erniecohen/dafny#287](https://github.com/erniecohen/dafny/issues/287)).  The handshake now
waits up to `/solverIdleTimeout:<seconds>` (default 300), a safeguard against a hung solver;
end of output, an I/O error or a disposed transport also retire the checker.  The hidden
`/legacySolverIdleTimeout:1` restores the 100 ms wait for comparison.  See `REVIEW.md`.

`UnsatSolver`, the controllable fake solver used by unit tests, now reserves each
response before waiting for its check-sat permit. A cancelled read could otherwise
overlap the next read and make a later resource response wait for an extra permit
indefinitely. The regression controls the old reader's continuation and requires
both check-sat replies and the resource reply to complete with exactly two permits.
See https://github.com/erniecohen/boogie/pull/8#issuecomment-6847527024.

`ExecutionEngine.GetVerificationTasks` now monomorphizes polymorphic input when
`/typeEncoding:m` is selected, after typechecking and before preparing tasks. Unsupported
polymorphism and expanding type cycles are rejected with `ArgumentException` instead of
reaching the solver. Arguments/predicates encoding behavior is unchanged.

Monomorphization recognizes ground bitvector width proxies in already typed
inputs and materializes their stable width, instead of rejecting valid input as
unsupported polymorphism. General unresolved type proxies are still rejected.

Under `/typeEncoding:m`, monomorphization replaces a quantifier with no bound variables by its
body, as the other encodings do, instead of sending an empty quantifier that the solver rejects.
It also keeps the `hideable` flag on the axioms it splits and instantiates, so that `hide` prunes
under `:m` as it does under `:a`, and a `reveal` of a polymorphic function covers its instances.
The arguments and predicates encodings are unchanged.  See `REVIEW.md` and
https://github.com/erniecohen/dafny/issues/281.

The new opt-in `/cacheBackground` restarts a prover's context for a split whose pruned declarations,
seed, type encoding types and SMT options are those of the context it holds, instead of
translating, erasing and printing them again.  Each solver gets the same commands, byte for byte,
in the same order, so resource counts are unchanged.  The separate opt-in
`/scheduleByImplementation` lets an implementation's splits run one after the other on one prover,
so that more contexts are restarted; it changes which solver process verifies which split, so
resource counts can differ from a run without it.  See `REVIEW.md`.


- Add opt-in `/monomorphicSharedLiterals:1` to preserve shared Boolean constants
  during monomorphization so passification can recognize equal incarnations at
  joins. This avoids redundant definite-assignment proof contexts, but can change
  solver costs in either direction. Defaults and the arguments and predicates
  encodings retain their existing input.
  See https://github.com/erniecohen/dafny/issues/281 .

- Add `CheckerPool.Release(Program)`: a client that will not verify a program again can make the
  idle checkers last set up for it forget it and drop their prover's managed context, including
  the VC variables the translator keeps for every program's globals and locals, so that the
  program and its variables can be collected.  The solver is sent nothing, and gets the same commands with or without
  a release.  No option is added and no output changes.  See `REVIEW.md` and
  https://github.com/erniecohen/dafny/issues/241 .

Implementation resource totals now use 64-bit integers. Summing many assertion
batches no longer throws under `/verifyAsTasks` or wraps in the sequential
pipeline. Text and XML field formats are unchanged; individual batch counts
remain 32-bit integers. Clients storing `ImplementationRunResult.ResourceCount`
or `ConditionGeneration.ResourceCount` in 32-bit integers must widen those
storage locations. See https://github.com/erniecohen/dafny/issues/659.

Per-VC solver resource counts are parsed, retained and reported as signed 64-bit integers, including XML assertion-batch metrics. Small counts retain their existing numeric text. This supports wide resource reporting in erniecohen/dafny issue 118.


- Fix a soundness bug in lambda lifting. A quantifier or let expression with attributes inside
  a lambda, for example `{:weight 3}`, could exchange the values of the variables that the lambda
  captures, so that a false assertion verified; so could a captured variable that is only in a
  trigger. A weight inside a lambda now also reaches the solver. Programs without such a lambda
  give the solver the same input as before. See `REVIEW.md` and
  https://github.com/erniecohen/dafny/issues/796 .

- Fix a second soundness bug in lambda lifting. Inside a polymorphic lambda, or a lambda with a
  polymorphic quantifier, an expression such as `nil(): L A`, whose type arguments mention the
  bound type variable but which mentions no bound variable, was moved out of the scope of that type
  variable. Under `/typeEncoding:p` and `/typeEncoding:a` a false assertion could verify. Programs
  without a type variable bound by a lambda or inside one give the solver the same input as
  before. See `REVIEW.md` and https://github.com/erniecohen/dafny/issues/797 .

- Fix a crash under a time limit. If the solver took longer than the limit to accept a check, for
  example because it was slow to start, Boogie ended with an unhandled `TimeoutException`. The
  check now times out like any other, and the solver is used again once it answers. A check that was
  given up on or cancelled while it waited for the solver can no longer reach the solver later.
  Checks that start within their time limit give the solver the same input as before. See
  `REVIEW.md`, https://github.com/erniecohen/dafny/issues/805 and
  https://github.com/boogie-org/boogie/issues/1238 .

- Fix two crashes when a verification engine is disposed. A task that was still running could fail
  with a `ThreadInterruptedException`, for example while it waited for a lock, and disposing could
  fail with a `NullReferenceException`. A running task now goes on to its end. See `REVIEW.md` and
  https://github.com/erniecohen/dafny/issues/881 .

- Fix a soundness bug in the interval inference (`/infer:j`), which Dafny turns on by default. For
  `x * y` with two negative lower bounds it took the product of those bounds as an upper bound, and
  the rules for `div`, `mod` and `/` allowed a divisor of 0. A Dafny program over reals could prove
  `false`. A proof that relied on such a bound now needs it stated. See `REVIEW.md` and
  https://github.com/erniecohen/dafny/issues/1070 .

- Fix a crash on programs that use `**` under the default type encoding, and drop a wrong interval
  rule for `**`. Every query now declares `real_pow`, and models show it.

- Fix a soundness bug with `{:builtin}` functions. One whose string is a name that Boogie gives to
  a symbol of its own, such as a bound variable, became that symbol. Boogie now picks another name
  for its symbol, or reports an error where it cannot.

- Fix a soundness bug in calls. The `where` clause of a call's out-parameter was assumed before the
  call's precondition was checked, and about the state at entry to the implementation. A call to a
  procedure with an unsatisfiable `where` clause, which Dafny emits for a result of an empty type,
  proved its own precondition. A proof that relied on the early assumption can now fail. See
  `REVIEW.md` and https://github.com/erniecohen/dafny/issues/1082 .
