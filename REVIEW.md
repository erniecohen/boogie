# review/3.5.5: Boogie 3.5.5 with a soundness fix

This branch is Boogie 3.5.5 (tag `v3.5.5`, commit `d90c6c9`) with a fix for
[boogie-org/boogie#1168](https://github.com/boogie-org/boogie/issues/1168).  Its NuGet
packages have the version `3.5.5-review.37e4435d`, and the tag `v3.5.5+review.37e4435d`
marks the release that carries them.  It is the Boogie that the review line of the Dafny
fork [erniecohen/dafny](https://github.com/erniecohen/dafny) builds against.

The same fix, ported to upstream's `master`, is offered to boogie-org/boogie as a pull
request from the branch `fix/1168-guarded-casts`.

## The fix

| commit | test | issue | what it changes |
|---|---|---|---|
| `6a5b595` | `f755745` | [#1168](https://github.com/boogie-org/boogie/issues/1168) | Under `/typeEncoding:a`: no reverse cast axioms; no retyping of a quantifier's `int` (`bool`, ...) variables to `U` for the sake of its triggers; and a value of a built-in type is passed to a `U` parameter as a cast, also when its translation is already a `U` term. |

The fix commit's message says what each part changes and why the result is sound.  In
short: the reverse cast `forall x: U :: B_2_U(U_2_B(x)) == x` says that every value of `U`
is a `B`, which for `bool` bounds `U` to two elements while the left inverse for `int`
makes it infinite, so the axioms had no model.  The retyped quantifiers were equivalent to
the originals only under the reverse casts, so they go too, and the cast normal form keeps
the proofs that relied on the reverse casts to join a value with its cast.  Boogie's
remaining axioms under the encoding hold in a model where `U` is a tagged union of the
values of every type.  The predicates and monomorphic encodings are unchanged.

## Tests and release notes

`f755745` adds two tests to `Test/test21`, the type-encoding suite, in the style of
`issue-735.bpl`:

- `issue-1168.bpl`, the issue's program, ending in `assert false`;
- `issue-1168-redo.bpl`, which shows that dropping the reverse casts alone is not enough.

Each runs `/typeEncoding:a`, `:p` and `:m` with model-based quantifier instantiation.  Both
fail under v3.5.5, where `/typeEncoding:a` proves `assert false`, and the second also fails
with the reverse casts dropped and the retyping kept.  Both pass with the fix, under Z3
4.11.2 (the version the test suite assumes), 4.12.1, 4.16.0 and 5.1.0, in batch mode too.

`8f4eaef` is upstream's `5b67826` (#1160), cherry-picked: it replaces the `%T`
substitution, which the current `lit` has removed, in `inline/expansion2.bpl`.

Upstream keeps no change log in the repository; its releases are GitHub releases.  This
line's release notes are `.github/review/release-notes.md`, which the release carries.

## The version, and how to check it

`37e4435d` is the first 8 hex digits of the sha256 of the change that the line's product
commits make to files that v3.5.5 already has:

    git diff --diff-filter=M --abbrev=7 v3.5.5 6a5b595 | sha256sum

`6a5b595` is the last product commit, the last commit that changes a file the packages are
built from.  The product is everything outside `Test/`, `.github/` and this file.  The
commits after it add tests, CI and documents, and keep the version.  The rule on this
branch:

- a commit that changes or adds a product file is a new last product commit, and gets a
  new version and a new tag;
- any other commit keeps them.

`.github/review/base` names the base and the last product commit, and CI's
`.github/review/version.sh` computes the version from them and fails if a later commit
changes a product file.

The packages' version is `3.5.5-review.<hash>`, with a prerelease label, so that NuGet can
never take it for, or quietly replace it with, upstream's `3.5.5`.  The tag,
`v3.5.5+review.<hash>`, names the same build the way the Dafny fork names its builds of an
upstream release.

## CI

`.github/workflows/review.yml` replaces upstream's workflows on this branch, because on a
tag they publish to nuget.org.  Its jobs `test` and `lean-auto` are upstream's own test
jobs, without the deployment steps: the parser check, the build with warnings as errors,
the unit tests and the whole `lit` suite with Z3 4.11.2, in Debug and Release and with and
without batch mode, and the Lean backend's tests.  They take master's limits, and give
each test's Boogie process 300 s instead of `lit.site.cfg`'s 110 s: in batch mode on
GitHub's runners, v3.5.5's `civl/large-samples/GC.bpl` takes longer than 110 s and is
aborted, with the fix and without it (its 2,772 queries do not use the arguments encoding,
and the fix sends the solver the same queries).  The job `packages` builds and packs the
14 packages of an upstream release at this line's version.  On a tag, `release` checks that
the tag names the version and attaches the packages, with their sha256 sums in
`SHA256SUMS`, to a GitHub release.

## Returning pooled solvers to idle

After a proof, `Checker.GoBackToIdle` waits for the solver's existing ping before
returning its checker to the pool. Its former 100 ms deadline retired even healthy
solvers when output draining or scheduling took longer. This changed physical
solver histories independently of the proof time limit, including `/timeLimit:0`.
See https://github.com/erniecohen/dafny/issues/287 .

The default now uses `/solverIdleTimeout:<seconds>`, a separate hang safeguard
(default 300 seconds, accepted range 1..86400). A handshake taking, for example,
one second keeps its solver. A handshake that never replies is closed at the
safety bound and its pool slot is released for a replacement. Stdout EOF wakes
the response parser after buffered output drains; EOF, I/O failure and a disposed
transport also retire the checker. The safety bound is still a wall-clock limit:
this removes the short scheduling deadline, and does not promise retention under
arbitrarily long stalls. No extra request, assertion or solver option is sent.
Native solver history survives logical reset, so changes to reuse can change
resource counts of later tasks even when their own command bytes agree.

This determinism fix is on by default. The hidden `/legacySolverIdleTimeout:1`
restores the original 100 ms wait, timeout-only recovery and EOF handling; it
ignores `/solverIdleTimeout`. `/legacySolverIdleTimeout:0` selects the new policy.
The legacy option is for comparison and migration, not ordinary operation.

`IdleHandshakeTest` withholds a fake solver's pong and advances a manual clock:
the original/legacy policy closes it at exactly 100 ms, while the default keeps
it after one second and reuses it only after the pong. Failure and hang tests
check replacement and a usable pool slot. A real child process consumes a ping
and exits without replying, checking EOF propagation without a loaded machine.
Successful fake handshakes send identical complete command sequences in both
modes. `Test/commandline/IdleHandshake.bpl` checks the same 1 verified / 1 error
result in both modes, including an inhabited failing false assertion.

## Deterministic numeric declaration hashes

`/deterministicLiteralHashes:1` opts into process-independent hashes for numeric
literals when `/normalizeDeclarationOrder:1` sorts declarations. It covers integers,
normalized decimal reals, bitvectors and IEEE floating-point representations, including
signed zero and special values, and canonical floating-point rounding modes.
String literals already have this property; rounding-mode literals wrap strings and
now use the same deterministic string hash in the opt-in path. Rational is
not a literal-expression value; decimal and floating-point literals are hashed directly,
without using Rational or its ordinary hash code.

The option defaults to 0, preserving the existing ordering path and ordinary equality
hashes. Enabling it can change solver costs and outcomes at a resource limit. It has
no effect with declaration normalization disabled or a nonzero random seed. Hashes
remain ordering hints, not numeric equality tests; collisions remain possible, as with
the previous ordering. No axiom or verification condition is added or removed.

`Test/test21/issue-30.bpl` compares complete solver queries through check-sat from fresh processes and checks
that disabling declaration normalization ignores the option. Unit tests cover fixed
integer hash vectors, decimal normalization, floating-point representations, culture
independence, and solver-log invariance under declaration reordering and renaming.

The query comparison validates the trailing response/cleanup commands separately.
Batch mode does not send its final pop to the solver, and logging that pop can race
with disposal; its optional presence must not fail the ordering regression.

## Printing keeps the parentheses that parsing needs

The parser builds a chain of `+`, `-`, `*`, `div`, `mod`, `/`, `&&`, `||` or `<==>` to the
left, and a chain of `==>` or `**` to the right.  `BinaryOperator.Emit` printed an operand of
the same binding power without parentheses on the right of `+`, `*`, `&&`, `||` and `<==>`,
and on the left of `**`, so a printed program could parse to a different tree:
`a && (b && c)` printed as `a && b && c`, which parses as `(a && b) && c`, and
`2 * (3 div 2)` as `2 * 3 div 2`, which is `(2 * 3) div 2`.  It now parenthesizes those
operands, as it already did the right operand of `-`, `div`, `mod` and `/` and the left
operand of `==>`.

Only printed text changes, such as that of `/print` and `/printInstrumented`, and the
checksums that `/verifySnapshots:2` and above compute from printed commands.  A program
verified without being printed and parsed again sends the solver the same queries.

The unit test `PrintAssociativity` parses each binary operator nested both ways, prints it,
parses the printed text, and checks that the tree and the printed text come back the same.
`Test/test0/PrintAssociativity.bpl` prints a program with every operator nested both ways,
prints the printed file again, and compares the first print with its expected output and the
second with the first.  Two
expected outputs gain the parentheses: `test0/PrettyPrint.bpl.expect` in 5 lines and
`aitest0/constants.bpl.expect` in 8.

## Printing keeps hideable axioms hideable

`Axiom.Emit` printed `axiom`, the attributes and the expression, and dropped `Axiom.CanHide`,
which the parser sets from the keyword `hideable` and a front end sets on definition axioms
(Dafny does, on each function's).  Pruning refuses the edge from a hidden function to an axiom
only when the axiom is hideable, so in a printed program `hide` pruned nothing: the hidden
definitions, and everything they reach, came back into the solver's context, and the printed
program could prove what the original does not.  `Emit` now writes `hideable axiom`, at the top
level and in a uses clause, where the parser already reads it.

This changes a default, because without it a printed program means something other than the
program printed.  A program without hideable axioms prints as before, and a program verified
without being printed and parsed again sends the solver the same queries.

`Test/pruning/PrintHideable.bpl` verifies a program with a hideable axiom at the top level and
one in a uses clause, prints it, and verifies the printed program: both give 1 verified and 2
errors, where the printed program used to give 3 verified.

## Printing definition axioms in place

A definition axiom belongs to the functions and constants that hold it
(`Function.DefinitionAxiom` and `OtherDefinitionAxioms`, `Constant.DefinitionAxioms`), and
pruning follows an edge from each owner to it.  A front end builds programs that uses clauses
cannot express.  Dafny gives a nullary datatype constructor `#C` and its identifier constant
`##C` one axiom, `DatatypeCtorId(#C()) == ##C`, which both own; and it adds a definition axiom
to the top-level declarations when it makes it, often long after its owner.  The printer prints
an owned axiom in the uses clause of each owner, and not at its own position, and the parser
makes a new axiom for each uses clause, just before the owner.  So a printed program has two
copies of a shared axiom, one live with each owner (and if the axiom has a `{:name}`, the
printed program does not resolve); its definition axioms move, which changes the order of the
solver's input under `/normalizeDeclarationOrder:0`; and a function's own definition axiom comes
back as one of its uses-clause axioms.

The opt-in `/printDefinitionAxiomsInPlace` prints the top-level declarations once each, in
order, with no uses clauses.  An owned axiom names its owners in attributes, printed before its
own:

- `{:definition_of_function "f"}`: it is `f`'s `DefinitionAxiom`, as a function body makes it;
- `{:used_by_function "f", "g", ...}`: it is in their `OtherDefinitionAxioms`;
- `{:used_by_constant "c", "d", ...}`: it is in their `DefinitionAxioms`.

`Axiom.Resolve` attaches the axiom to each owner named, and removes the attributes, so the
printed program parses and resolves into the same declarations, in the same order, with the
same attributes and owners, and so with the same pruning edges.  An undeclared owner is a
resolution error.  `/printSplitDeclarations` prints a split's declarations the same way under
the option, naming the owners among them.  An owned axiom that is not a top-level declaration
is not printed, since pruning never sends it to the solver.  Dafny passes Boogie options through
`--boogie`, so `--boogie /printDefinitionAxiomsInPlace` reaches the printer of `--bprint`.

The option is off by default, and without it printing is unchanged apart from `hideable`.  It
changes only printed text.  Verification changes only for a program that writes the owner
attributes, which Boogie ignored before.

The unit tests `PrintRoundTripTest` build a program in the shape Dafny builds: a shared axiom,
definition axioms after their owners, hideable definition axioms and a function body.  They print
it, parse the printed text and resolve it.  With the option, the declarations, their order, their
attributes and their owners come back the same, printing the result gives the same text, and
the solver gets the same queries (`SOLVER=noop` logs, `/normalizeDeclarationOrder:0`).  Without
it, the shared axiom comes back twice and the queries differ.  `Test/pruning/PrintDefinitionAxiomsInPlace.bpl`
writes the attributes by hand, prints the program with the option, checks that each axiom is
printed once, in place, with its owners, prints the printed program again and compares, and
verifies both: each gives 4 verified and 1 error.  One of its procedures verifies only if the
constant still owns the shared axiom.  No expected output changes.

## Printing keeps the attributes of if commands and assignments

`IfCmd.Emit` printed `if (guard)` and `else if (guard)`, and `AssignCmd.Emit` printed
`x := e`, and both dropped the command's attributes, although the parser reads them, after `if`
and after `:=`.  A front end sets them: Dafny marks the if commands of its `if` statements and
`match` cases with `{:allow_path_isolation}`, which desugaring copies onto the jump to the
branches and which `{:isolate "paths"}` splits at, and gives assignments an `{:id}`.  So a printed
program could split differently: an assertion `{:isolate "paths"}` after an `if` statement was
one task in the printed program and one per path in the original.  The printer now writes
`if {:attr} (guard)`, `else if {:attr} (guard)` and `x := {:attr} e`.

This changes a default, as `hideable` did: without it a printed program means something other
than the program printed.  A command without attributes prints as before, and a program verified
without being printed and parsed again sends the solver the same queries.

`Test/test0/PrintCommandAttributes.bpl` prints a program with attributed if commands and
assignments, checks the printed attributes, prints the printed program again and compares.  The
unit test `PrintFidelityTest.PrintedIfAttributesKeepThePathSplits` checks that the printed
program has the original's path splits and queries.

## Verifying as tasks: `/verifyAsTasks`

A front end such as Dafny verifies a program it has built through
`ExecutionEngine.GetVerificationTasks`: it resolves and type checks the program, coalesces
blocks, prepares each implementation, and makes one task per split.  The command line verifies
through its own pipeline, `ProcessProgram`, whose `ResolveAndTypecheck` also runs the CIVL type
checker.  That checker prunes every implementation in place (`PruneUnreachableBlocks`, in
`LinearTypeChecker.VisitImplementation`): it cuts the edges out of blocks that assume `false`, and
reorders the blocks, before blocks are coalesced.  A join reached from a branch that ends in
`assume false` then has a single predecessor and is merged into the other branch, where the task
pipeline keeps it a block of its own.  So the command line sends the solver different queries for
the same program.

The opt-in `/verifyAsTasks` makes the command line verify through `GetVerificationTasks` and run
the tasks, and report the results as it reports its own: per implementation, with the same
outcome, error and trailer messages, and per split as an assertion batch in `/xml`.  A program then
gets the preparation, the splits and the queries it gets from a front end; a split's prover log is
named `<implementation>_split<n>`, as there.  It refuses a program with CIVL declarations, which
the task pipeline does not support. Under the monomorphic encoding, the task API monomorphizes
a polymorphic program after typechecking, as `ResolveAndTypecheck` does.  Without the option the command line is unchanged.

`Test/commandline/VerifyAsTasks.bpl` verifies a program with and without the option and checks
that both report the same error and the same counts.  The unit tests
`PrintFidelityTest.VerifyAsTasks*` check that the option sends the queries of the tasks, that
without it the command line's queries differ as before, that it counts as the command line does,
that it refuses CIVL, and that it monomorphizes polymorphic programs.

## Structural literals: `/structuralLiterals`

Two decisions depend on which expression object a literal is, and a printed program cannot say.
Desugaring a structured `if` or `while` assumes `Expr.Not(guard)` on the branch where the guard is
false, and `Expr.Not` folds only the shared objects `Expr.True` and `Expr.False`: a front end that
guards with `Expr.True` gets `assume false`, a dead branch, and the same program printed and
parsed gets `assume !true`, which is not pruned.  And passification keeps a variable's incarnation
at a join only if every predecessor holds the same expression object for it: a front end that
assigns the shared `Expr.True` on two branches keeps the variable `true`, and the printed program,
with two parsed literals, gets a new incarnation and an equation on each branch.

The opt-in `/structuralLiterals` makes both decisions by value.  Resolution folds the negation of a
boolean literal in the assumptions with the attribute `{:partition}` that desugaring makes, and the
join treats two literals of the same value, or two identifiers of the same variable, as the same
incarnation.  Both are sound: a folded assumption is equivalent to the original, and two
expressions that the join identifies denote the same value.  Passed to both, a front end's
in-memory program and its printed form get the same queries.  The option can change the queries,
and so the solver's work, of a program built in memory, and it changes nothing without it.

The unit tests `PrintFidelityTest.StructuralLiteralsMakeThePrintedProgramSendTheSameQueries` build
the two cases in memory with `Expr.True`, print them, and check that with the option the printed
program sends the same queries, and that without it the queries differ, as before.

## A Reset after a FullReset sends the current context's background

`SMTLibInteractiveTheoremProver` caches the background of a context, every declaration and
axiom sent before the first check, in `CachedCommon` when that check is prepared, and sends it
again after each `Reset`, which `(reset)`s the solver between the checks of one context.
`FullReset`, which starts a new context for a split (`Checker.Target`), cleared the background
but kept the cache, and `Check` set the cache only when it was empty (`??=`).  So the first
check of every later context put the first context's background back, and the next `Reset`
sent it: the solver got the first context's declarations and axioms instead of the current
one's.  A function that the first context pruned is undeclared, and Z3 stops with
`unknown constant`; an axiom that the current context hides is asserted.  `FullReset` now drops
the cache and `CachedAxBuilder`, which the first check of the new context sets again.  The cache
is now the background's length, `CachedCommonLength`, not a copy of it: between `FullReset`s the
background is only appended to, so cutting it back to that length restores the cached text,
where each context used to copy it twice, as a string and into a new builder.  On Dafny's Std,
with a context for each of 7,611 splits, those copies were about 2% of the allocation.

A prover reaches a `Reset` after a `FullReset` when one implementation has several splits and
the checks of a later split reuse the prover without targeting it again, as the command line's
verification of an implementation does (`/vcsSplitOnEveryAssert`, `{:split_here}`, ...).  The
task pipeline that Dafny uses targets the prover for every split, so its queries do not change.
Elsewhere, only the background sent after such a `Reset` changes, to the one the context sent
first.

`Test/commandline/SplitSetup.bpl` verifies three procedures under `/vcsSplitOnEveryAssert`
with one prover: Z3 stopped with `unknown constant` before, and all three verify now.  The unit
test `SplitSetupTest.ResetSendsTheBackgroundOfItsOwnContext` checks in the whole command stream
that every background sent after a `Reset` is the one its context sent first.

## Setting up a split: `/cacheUsedTypes` and `/lockFreeExpansion`

Two opt-in options take Dafny-process work out of setting up a prover for a split.  Neither
changes a byte of what the solver gets.

`Checker.Target` collects the basic types for which the arguments and predicates encodings
declare casts by visiting the whole program, entering no implementation but the split's, once
for every split.  On Dafny's `Test/dafny/Seq.bpl` under `/vcsSplitOnEveryAssert` (612 splits,
4 cores, `SOLVER=noop`) the visits took 6.2 s of the process's 12.7 s of CPU.  Under
`/cacheUsedTypes` the types come from a cache of each declaration's own types, in the order the
visitor meets them first, and only the split's implementation is visited again
(`VCGeneration/UsedTypes.cs` says why the list is the same, in the same order, with the same
objects).  The cache holds a declaration weakly and assumes that a declaration other than an
implementation does not change after verification starts.

`Boogie2VCExprTranslator` translates the body of an `{:inline}` function at each call while it
holds a lock on the function.  The translation reads the function and writes only its own
prover's translator and expressions, so the lock guards nothing that another prover shares, but
every prover that expands the same function waits for the others.  Profiles of `dafny verify` on
Dafny's standard library with 18 cores found 18.9 s of threads waiting there.  Under
`/lockFreeExpansion` the translation takes no lock.

The background itself is not cached.  The task proposed caching the erased and printed
background of a program once and sending it after every reset; but under pruning each split
gets its own background, the pruned declarations of its implementation, so the cache would key
on the split's declarations.  On `Seq.bpl`, 74 checks had 71 distinct backgrounds, and the
backgrounds are 62% of the bytes sent.  The text of one declaration cannot be cached either: the
namer gives a name the suffix `@@<n>` by the names it has given before in the context, so the
1,506 distinct axiom texts of the 74 backgrounds are 645 axioms.

The unit tests `SplitSetupTest` compare the whole command stream of a program with basic types
first met in different declarations, a polymorphic function and map, inline functions, hideable
axioms with `hide` and `reveal`, and implementations with their own `{:random_seed}` and
`{:rlimit}`, with and without both options: under both encodings, with and without pruning,
with declaration normalization, without it and with a random seed, and with and without
`/vcsSplitOnEveryAssert`, through the task pipeline and through the command line.  They fail if
the cached types come in another order.  `Test/commandline/SplitSetup.bpl` compares the command
streams of the command line with `cmp`.

## Canonical payloads in the arguments encoding's map rows

The same-index read-over-write row now requires native-result payloads to be
canonical: for each used native sort B, `resultType == BType` implies
`B2U(U2B(value)) == value`. The result type code is instantiated from the map
skeleton's actual free and bound type parameters, using the existing cast
functions. Non-native result codes impose no premise. The other-index row,
left inverses and cast normalization are unchanged.

This is a weakening only. A statically native store supplies `B2U(b)`, which
satisfies the premise by the existing left inverse. The old unrestricted row,
together with decoded Boolean extensionality, made the Boolean decoder injective
on all raw values, bounding the common carrier to two elements. Restricting the
row removes that derivation; it does not establish a complete soundness theorem
for native indexes, polymorphic maps, or the entire translated Dafny theory.
See https://github.com/erniecohen/dafny/issues/284.

The hidden `/legacyNoncanonicalMapPayloads:1` option restores the original row
for comparison and migration only. It is off by default. The regression
`Test/test21/issue-284-canonical-payloads.bpl` retains native, non-native and
polymorphic store laws and a failing false assertion. The supplied research
witnesses and SMT obligations are retained under `Test/test21/issue-284-evidence/`.

## Reserving fake-solver responses before waiting

`UnsatSolver`, used to control check-sat replies in unit tests, formerly inspected
the next response, waited on its semaphore, and only then removed that response
from the queue. Cancelling a check-sat wrapper leaves the underlying read alive.
When the next run starts, both reads can inspect the same queue head. If the old
reader's continuation is delayed, the new reader can consume the first unsat and
start its resource request while the second unsat is still queued. The resource
request then waits for a third check-sat permit, although its own response is
already queued. The two permits released by the cancellation test cannot finish
that read.

The fake solver now removes and reserves each response before waiting on the
semaphore, and waits only when its reserved response is unsat. This changes no
real solver transport, idle-handshake policy, verification condition or axiom.
It is a candidate explanation for the intermittent test hang discussed at
https://github.com/erniecohen/boogie/pull/8#issuecomment-6847527024; the original
CI dump was not retained, so that attribution remains unconfirmed.

`UnsatSolverTest.CancelledReaderDoesNotGateTheNextResourceResponse` uses a
controlled synchronization context to hold the cancelled reader's continuation.
It starts the next check-sat read, releases exactly two permits, and requires the
following resource response to complete without another permit. The test fails
on the old implementation at that assertion, and has bounded waits and cleanup.

## Monomorphization through the task API

`GetVerificationTasks` now monomorphizes a polymorphic program under `/typeEncoding:m`,
after typechecking and before dead-variable elimination. Previously only the command-line
`ResolveAndTypecheck` path did so, and front ends could send unspecialized type variables
to the solver. Programs with unsupported polymorphism or an expanding type cycle raise
`ArgumentException`, just as resolution/type errors do in this API; the command-line path
continues to return `FatalError`. Already monomorphic programs skip the transformation.
An explicitly selected arguments or predicates encoding stays selected in the task API.
No axiom is added and no default encoding changes.

`MonomorphizationTest` exercises the API with polymorphic functions and quantified axioms,
a valid proof and an `assert false` control, all three encodings, already monomorphic input,
and both monomorphization failure statuses. `/verifyAsTasks` uses the repaired API too.

The task API also accepts ground bitvector width proxies left by typechecking an
already typed expression. `BvConcatExpr.Typecheck` creates a fresh width proxy, but
an enclosing pretyped application keeps its previous type instantiation and need
not unify that fresh proxy with a concrete type. `BvTypeProxy.BvBits` specifies the
stable width after typechecking even when `ProxyFor` is null. Such proxies have no
free type parameters: the monomorphizability checker accepts them, and the
monomorphization duplicator materializes `Type.GetBvType(node.BvBits)`. This uses
the same width as SMT translation already does and adds no fact or axiom. General
unresolved type proxies remain unsupported. A unit test supplies a program that
has already been typechecked, then verifies its concatenations and a false control
through the API. Arguments and predicates encodings are unchanged.

## Monomorphization keeps empty quantifiers and hidden axioms out of the solver

Two defects of `/typeEncoding:m` reported in
https://github.com/erniecohen/dafny/issues/281, both in `Source/Core/Monomorphization.cs`:

- **A quantifier that binds nothing.** The parser rejects `forall :: e`, but a front end can
  build such a quantifier through the API. Dafny does, for the prefix predicate of a
  nullary least predicate. The type erasers of `/typeEncoding:a` and `:p` drop a
  quantifier left without bound variables. The monomorphizer dropped one only when
  instantiating a polymorphic quantifier, so a monomorphic empty quantifier reached the
  solver as `(forall () ...)`. Z3 rejects that, and every task that included the axiom
  failed with a prover error. `PolymorphicMapAndBinderSubstituter` now replaces such a
  quantifier by its body, which is equivalent. A program that is already monomorphic
  skips the monomorphizer in the task API, so an empty quantifier built there still
  reaches the solver; Dafny's programs are polymorphic, so Dafny does not reach that case.
- **Hidden axioms.** The monomorphizer splits every axiom at its top-level conjunctions and
  instantiates polymorphic axioms, and created the new axioms without their `hideable`
  flag. Under `/typeEncoding:m`, `hide` therefore pruned nothing: every reachable
  definition axiom was sent, also those of functions the program hides. That is sound,
  since it only adds facts that hold, but it changes the proof context, and Dafny's
  `hide *` relies on it to keep contexts small. The split and instantiated axioms now
  keep the flag. Because hiding now applies, a `reveal` of a polymorphic function must
  also reach its monomorphized instances: `RevealedState.IsRevealed` looks up an
  instance's declared function through `OriginalDeclWithFormals`, which the monomorphizer
  already records. Under the other encodings no function has an original, so pruning is
  unchanged.

Neither change adds a fact or an axiom, and neither reaches `/typeEncoding:a` or `:p`.

`MonomorphizationTest.TaskApiDropsQuantifiersThatBindNothing` builds an axiom with an
empty quantifier through the API, as Dafny does, and verifies a proof that uses it and an
`assert false` control under `/typeEncoding:m` and `:a`. It fails under `:m` without the
fix. `Test/pruning/RevealMonomorphic.bpl` hides a function with a split axiom and a
polymorphic function, and runs under `:m` and `:a` with one expected output: the hidden
assertions fail, and the revealed ones and a control without `hide` verify. Without the
fix, `:m` verifies all six.

## Restarting a context instead of setting it up again: `/cacheBackground`

Under pruning, `Checker.Target` sets a prover up for every split.  It does a `FullReset`, then
translates the split's pruned declarations into the prover's context.  The split's first check
then erases and prints them as the background, every declaration and axiom sent before its query.
On Dafny's standard library, 7,611 checks had 1,916 distinct backgrounds: the splits of an
implementation mostly share their pruned declarations.  The background was 86% of the bytes sent.

Under the opt-in `/cacheBackground`, a checker keeps the key of the context its prover holds:

- the program and the prover's context;
- the random seed;
- the basic types of the type encoding;
- the declarations in the order they are declared, which pruning, hide and reveal decide;
- the implementation's own SMT options, which the background sends.

When a split's key is the one held, the checker does not set the context up again.  The prover
restarts it instead (`TryRestartContext`): it sends the commands of a `FullReset`, then replays
exactly what the context's first check sent from there on: the commands before the check's `Reset`
and the background.  It sends and logs them as before, so the solver and the log get the same
bytes.

The state the context's checks start from comes back to what it was after the background:

- The namer: each check already uses a copy of the context's namer (`ResetNamer`).
- The type axiom builder: each check already uses a clone of `CachedAxBuilder`.
- The declarations collector: `MarkBaseline` and `RestoreBaseline` forget what is known or pending
  since the background, where a check's own `Push` and `Pop` leave what its counterexamples add.
- The named assumes of `/trackVerificationCoverage`, which decide whether an unsat core is asked
  for: they are reset to the background's.

A prover that has not finished a check of its context, or had errors, sets it up again, and so
does the batch mode prover, which does not restart contexts.

`/cacheBackground` does not change which checker verifies a split, or when: the pool hands out
the last checker made available, as without it.  Each solver therefore gets the same commands in the
same order as without the option, so its whole history, including the native state it keeps across
`(reset)` (see "Returning pooled solvers to idle"), is the same, and so are its resource counts.  A
context is restarted only when a checker's next split happens to have the key it holds: with one
core and the command line, which verifies an implementation's splits one after the other, that is
most splits.

The separate opt-in `/scheduleByImplementation` makes it so more often.  Under it, a checker that
comes back goes to a waiting split of the implementation it last verified, if there is one.  Else
it goes to the first waiting split whose implementation no checker is verifying.  An
implementation's splits then tend to run one after the other on one prover, and its context can be
restarted.  On `Test/dafny/Seq.bpl` split on every assertion (612 splits) through the tasks with 4
cores, 359 contexts are restarted with both options and 179 with `/cacheBackground` alone; one
prover restarts 364.  Each check's commands are still the same, but which solver process gets them,
and after which others, is not, so resource counts can differ from a run without the option, as
they can between runs with several cores.

The unit tests `BackgroundCacheTest` compare every log of a program, without and with the option,
through the tasks and through the command line.  The program has implementations with several
splits of the same declarations, two with the same declarations and different SMT options, hide and
reveal, a seed of its own and a failing assertion.  The configurations are:

- both encodings;
- with declaration normalization, without it and with a seed;
- with `/trackVerificationCoverage` and with 4 cores;
- with pruning off;
- with 4 cores and `/scheduleByImplementation`.

The tests check that contexts were restarted, and they fail if the key leaves out the SMT options.
`OnlyTheSchedulingOptionChangesTheOrderOfChecks` starts the tasks interleaved, the first split of
each implementation, then the second of each, and so on, on one prover.  The prover's whole log is
the same without `/cacheBackground` and with it; with `/scheduleByImplementation` too, each
implementation's checks run one after the other.  The test fails if `/cacheBackground` alone
schedules by implementation.

`CacheBackgroundAloneKeepsTheResourceCountOfEveryCheck` runs the program with the solver on the
path, with 1 core and with 3.  A gate in front of each solver process holds every check until all
checks that can run have reached their gates, and then lets one go, so that the same checks run on
the same processes in the same order in every run; the test checks that two runs without the option
agree.  The resource count of every check is then the same without the option and with
`/cacheBackground` alone.  The test fails if `/cacheBackground` alone schedules by implementation.

`ACheckerThatCannotBeMadeIsNotCountedAsRunning`: under `/scheduleByImplementation`, a split whose
checker cannot be made, here because the solver cannot be created, no longer stays counted as
running its implementation.  The restart and setup counts, and the `/trace` line that reports them,
are each pool's own.

The key compares declarations by reference, as `/lockFreeExpansion` reads them: a front end must
not change a function, axiom or constant in place once verification has started.
`Test/commandline/BackgroundCache.bpl` compares the whole command stream with `cmp`, with the noop
solver and with Z3, whose unsat cores `/trackVerificationCoverage` asks for.


## Shared Boolean constants in monomorphization

`/monomorphicSharedLiterals:1` opts into preserving the existing shared
`Expr.True` and `Expr.False` expressions in `MonomorphizationDuplicator`.
These constants have the built-in Boolean type, with no type parameter to
instantiate. Other expressions still follow the ordinary cloning and
type-instantiation path.

Passification compares incarnations by reference at control-flow joins unless
`/structuralLiterals` is enabled. Cloning a shared constant independently in each
branch loses that equality, introducing unnecessary join incarnations and
changing subsequent proof contexts. In Dafny, this affects definite-assignment
trackers and the proof splitting of `BatchArrayWriter.Invoke`; see
https://github.com/erniecohen/dafny/issues/281 .

This preserves existing sharing rather than canonicalizing arbitrary literals.
It adds no axiom, assumption or asserted fact. Both versions express the same
Boolean values; retaining their sharing lets the existing join simplification
apply. The arguments and predicates encodings do not call this duplicator.
Dafny defaults to the arguments encoding; standalone Boogie defaults to the
monomorphic encoding.

The option defaults to 0, retaining the original cloning path. Preserving
sharing changes proof contexts and names, and proof cost is not monotone in this
change. The unconditional prototype made `textbook/BQueue.bpl` hit its existing
limit in the Z3 4.11.2 CI configurations. Existing defaults therefore retain the
old behavior; clients can evaluate the sharing policy explicitly with
`/typeEncoding:m /monomorphicSharedLiterals:1`. This is an optimization option,
not a soundness fix or a new axiom family.

`MonomorphizationPreservesSharedBooleanConstants` checks both shared values on
two incoming branches, with sharing enabled and disabled. The option test checks
its default and range. Removing preservation, bypassing the option guard, or
reversing its parser each fails tests. The existing monomorphization controls
exercise successful polymorphic assertions and failing false assertions under
all three encodings with the option enabled.

The CLI controls in `Test/test21/shared-boolean-literals.bpl` check successful
polymorphic facts and rejection of `assert false` in all six combinations of
encoding (`m`, `a`, `p`) and policy (0, 1). The object-identity regression uses
the programmatic interface because textual serialization does not preserve
shared expression objects.

Dafny dependency adoption must use a released package and update
`docs/dev/design/241-option-audit.tsv` in the same dependency-update change.
Its audit enumerates the inherited prover interface; the new row is:

```tsv
prover	Microsoft.Boogie.CoreOptions.MonomorphicSharedLiterals		System.Boolean	execution	complete inherited prover interface enumerated and encoded before first query
```

The current pinned Dafny dependency does not have this property, so that row
belongs with dependency adoption rather than in Dafny's unchanged pinned tree.

## Releasing a program's checkers: `CheckerPool.Release`

An idle checker keeps the program it was last set up for, and its prover keeps that program's
context: the declarations it collected, the axioms and type declarations, the names, and the
recorded commands.  A client that verifies a sequence of programs in one process, as Dafny does
module by module, keeps every finished program alive through whichever checkers last served it.
The prover's expression translator also keeps, for as long as the checker lives, a VC variable for
every global, local and incarnation of every program the checker has translated, and the
code-expression converter of its last split; so even the programs a checker has moved on from keep
their variables, and the declarations those reach, alive.

`CheckerPool.Release(program)` tells the pool the program will not be verified again.  Each checker
that was last set up for it forgets it and drops its prover's managed context, including the
translator's variables and converter; the solver process stays up and is sent nothing.  A checker still finishing the program's last check, or still
draining its prover, is released once it is back in the pool, unless it is targeted again first.
The method returns the number of checkers released.

A released checker holds no program, so its next target begins with a `FullReset`, as for any
checker whose last program was another one.  The solver therefore gets the same commands, byte
for byte, with or without the release, including when the released program is verified again;
`ReleaseContext` resets only what `FullReset` resets before sending `(reset)`.  The release is a
memory measure only: it adds no option and changes no output.

`CheckerReleaseTest` checks:

- `TheSolverGetsTheSameCommands`: the logged commands of a run that verifies one program,
  releases it, verifies another and the first again are those of the same run without the
  release, under `/typeEncoding:a` and `:p`, with `/prune:1`, `/prune:0`,
  `/vcsSplitOnEveryAssert`, `/cacheBackground`, `/scheduleByImplementation` and
  `/trackVerificationCoverage`;
- `AReleasedProgramCanBeCollected`: without a release an idle checker keeps its last program
  and its variables alive (the positive control), and with one the program, its constants, and
  its implementations' formals and locals are all collected;
- `AReleaseDuringTheLastCheckIsDeferred`: a release made when a task reports its result, while its
  checker is still busy, takes effect once the checker is back in the pool;
- `OnlyCheckersOfTheProgramAreReleased`: releasing a program no checker was set up for, or another
  program, or the same program twice, releases nothing.

Sending `(reset)` from the release, keeping the program in the checker, releasing checkers of
other programs, dropping the deferral, or dropping a deferred release each fails a test.

## Implementation resource totals

https://github.com/erniecohen/dafny/issues/659 reports an overflow when a
procedure's assertion batches together exceed `int.MaxValue` resource units.
Task aggregation threw from checked `Enumerable.Sum<int>`; the sequential
worker silently wrapped its `int` accumulator. Both implementation totals now
use `long`. Per-split `VerificationRunResult.ResourceCount` and solver resource
limits keep their existing types and meanings. This changes no verification
condition, assumption, solver command or outcome.

Consumer review: task aggregation uses `ImplementationRunResult.TotalResourceCount`;
the sequential worker passes its long total through
`VerificationConditionGenerator`/`ConditionGeneration` to `ImplementationRunResult`.
Its trace interpolation and `XmlSink.WriteEndMethod(long?)` retain the decimal
format and XML attributes. Split trace/XML output, solver parsing, smoke-test
statistics and the per-split resource comparisons in tests retain `int` values.
No narrowing conversion remains in the implementation-total chain.

`ResourceCountTest` sums 540 batches and maximal individual counts, checks an
empty sum, and runs both actual pipelines with small and large synthetic solver
statistics. It checks the text total, XML method total and unchanged individual
batch counts. Those synthetic runs test reporting, not solver correctness.
`Test/commandline/ResourceCounts.bpl` separately checks a valid assertion, an
invalid assertion and a live `assert false` with a real solver in both modes.
Changing the task sum back to `int`, narrowing the sequential accumulator or
truncating output must fail the corresponding tests. External clients must
adapt to the widened public types before adopting the released packages.

## Lambda lifting: holes in attributes

https://github.com/erniecohen/dafny/issues/796: the default lambda lifting could give a
lambda's captured variables each other's values, so that a false assertion verified.

The lifting replaces the *holes* of a lambda, its largest subexpressions without bound
variables, by parameters of a new function.  A first traversal lists the holes and what
replaces them; a second one takes the next parameter for each hole it meets.  The two
disagreed, and each hole that only the second one met shifted the parameters after it:

- the attributes of a quantifier and of a let expression were not listed, although the
  second traversal visits them.  In `(lambda x: int :: (forall w: int :: {:weight 3} ...)
  && a <= x && x <= b)` the weight took the value of `a`, and `a` that of `b`;
- a quantifier added its triggers' replacements to its body's list in place.  A variable
  shares that list with its other occurrences, so in `(forall w: int :: {g(w, c)} p) && p`
  the second `p` brought `c` along.  This needs no attribute;
- templates were found by structural equality, which ignores triggers, attributes and the
  type arguments of a call, so that one node could get another one's replacements.

Now the attributes are listed, in the order of the second traversal; the list is copied;
and templates are found by node identity.  An attribute argument that mentions a captured
variable must be lifted like the body, since the generated axiom may not mention it, and
`{:add_to_pool ...}` passes its arguments to the solver.  A literal argument is no hole: it
stays as it is written, since `{:weight 3}` needs a literal.  That depends on its place and
not on the node, which can also occur in the body, where it is a hole.  A quantifier or let expression
whose attributes alone mention a bound variable is no hole either; it used to be moved out
of the scope of that variable.

The second traversal checks that each hole it meets is the next one listed, and that none
is left.  A disagreement is now an `InvalidOperationException`, not a wrong axiom.

This is on by default and has no option.  `/freeVarLambdaLifting` does not use this code.
The input to the solver changes only for a program with a lambda that one of the faults
applies to.  The attributes of the lambda itself are lifted as before, literals included.

`Test/test2/LambdaLiftingAttributes.bpl` has a verifying procedure and three failing
assertions for each kind of body, `LambdaLiftingAttributesPrint.bpl` checks the lifted
calls, an axiom, and the weight that the solver gets, and `CoreTests`' `LambdaLifting`
covers equal nodes and shared nodes that a client builds, and the check for disagreement.

## Lambda lifting: bound type variables

https://github.com/erniecohen/dafny/issues/797: a hole was a subexpression without bound
variables, but it could still mention a type variable that the lambda, or a quantifier in it,
binds.  The type arguments of `nil(): L A` are not determined by its arguments, so in
`(lambda<A> x: A :: len(nil(): L A) == a)` the call was lifted out of the scope of `A`.  Under
`/typeEncoding:p` and `/typeEncoding:a` the type argument that the solver got there had nothing to
do with the lambda's, and a false assertion could verify.  `/typeEncoding:m` instantiates the
program first and was right.

Now a function call or a map select or store is no hole if its type arguments mention a type
variable of the lambda or of a quantifier in it.  A quantifier is no hole if the type of one of
its variables mentions a type variable that is bound around it, which matters if its body does
not mention the variable.  Nothing else needs a check: a coercion has the type of its argument, a
let expression's variables have the types of its right-hand sides, and a nested lambda has become
a call whose type arguments include its free type variables.

This is on by default and has no option.  `/freeVarLambdaLifting` does not use this code.  The
input to the solver changes only for a lambda with a type variable bound by it or in it.  Such a
quantifier can also be split where it was lifted as a whole before, if its body's type arguments
mention its own type variable, just as for a bound variable; that is only another choice of holes.

`Test/test2/LambdaLiftingTypeVariables.bpl` has a verifying procedure and four failing
assertions, one of them `assert false`, for each of 12 kinds of expression, in all three
encodings.  `LambdaLiftingTypeVariablesPrint.bpl` checks what is lifted, also where the type
variable is bound outside of the lambda, and the expression must still be lifted.

## A solver that is slow to accept a check

https://github.com/erniecohen/dafny/issues/805 and
https://github.com/boogie-org/boogie/issues/1238: before each check Boogie resets the solver and
waits for its answer.  Under a time limit `SplitAndVerifyWorker` and `VerificationTask` waited for
that no longer than the limit, and then let the `TimeoutException` escape, which ended Boogie.
The wait that they gave up on went on, though: when the solver answered, it sent the check on a
checker that was back in the pool and could be running another one.  A cancelled verification
left the same wait behind.

Now `Checker.WaitForStart` waits for both.  If the time limit is reached first:

- the outcome of the check is a timeout, reported as any other, with a resource count of 0;
- the check never starts, whenever the solver answers;
- the checker returns to the pool only when the generation of the VC and the reset have ended and
  the solver answers, so the next check gets a solver that has started.  This has the bound
  of `/solverIdleTimeout`, after which the solver is closed and its slot in the pool released.  A
  solver that never answers therefore holds its slot for 300 seconds by default, as after a check
  that has run;
- if the reset fails after all, the checker is retired.

A cancelled check never starts either, and its checker returns to the pool in the same way.  A
prover that was closed no longer starts a new solver, which a reset did when it took the end of
the closed solver for a crash.  A checker that dies after its pool is disposed now closes its
solver, where releasing the slot threw first.

This is on by default and has no option.  A check that starts within its time limit gets the same
commands as before.  In batch mode the solver starts within the check, so nothing changes there.

`SlowSolverStartTest` holds back the answer of a fake solver that answers `unsat` to every check,
so that a check that starts after all would show up as verified, and covers both pipelines.
`Test/commandline/SlowSolverStart.bpl` runs a solver that takes 4 seconds to start: a check with
a limit of 1 second times out, and after it a false assertion is reported and a true one
verified.  With the usual solver the program has only the error.

## Disposing a scheduler with a running task

https://github.com/erniecohen/dafny/issues/881: `CustomStackSizePoolTaskScheduler.Dispose`
interrupted each of its threads, also one that was running a task.  If that task was waiting, for
example for a contended lock, or came to wait later, it failed with a
`ThreadInterruptedException`.  Dispose also emptied the queue of waiting threads without its lock.
If a thread started to wait at that moment, Dispose could throw a `NullReferenceException`.

This is a port of upstream pull request 1174, by Fabio Madge, without changes; it needed no other
upstream change.  The threads wait in `BlockingCollection.Take`, and Dispose cancels that wait and
nothing else.  Handing a task to a waiting thread no longer needs a thread pool thread either.
`AsyncQueue.Items` and `AsyncQueue.CancelWaitsAndClear` had no other user and are gone.

What Dispose does to each kind of task:

- A running task goes on to its end, and then its thread ends.  A task that never ends keeps its
  thread, where the interrupt could have ended it.  The threads are background threads, so they
  do not keep the process alive.
- A task that is still queued, or that is queued later, never runs and is not cancelled, so waiting
  for it does not end.  This is as before: the old code cancelled the waits of its own threads, not
  the queued tasks.  It includes the continuations of an async method that runs on the scheduler.
  A task that was started with a cancellation token still ends when that token is cancelled.

So an engine that owns its scheduler must be disposed only after its verification has ended or
been cancelled and awaited.  Boogie's own uses do that.  Dafny's language server and its
command-line verification share one scheduler that they never dispose, and cancel through tokens.
Its test generator does dispose an engine whose verification reached the generator's own time
limit, but it does not wait for that verification again.

`SchedulerDisposeTest` covers a task that waits for a contended lock when its scheduler is
disposed, idle threads, queued tasks, and the threads of 100 engines.  The tests that came with the
port are in `ExecutionEngineTest`.

## Interval rules, `real_pow` and the names of builtins

https://github.com/erniecohen/dafny/issues/1070: three ports of upstream pull requests by Fabio
Madge, 1159, 1166 and 1177.

**Interval rules (1159).**  Four rules of `IntervalDomain.cs` inferred bounds that need not hold.
For `x * y` with two negative lower bounds, the product of those bounds was taken as an upper
bound, which ignores large positive values.  The rules for `div`, `mod` and `/` accepted a divisor
that may be 0, whose result is unspecified.  Inferred facts are assumed at loop heads, so a false
assertion after any loop could verify.  Dafny turns this inference on by default, and a Dafny
program over reals proved `false` without any option.  The change only removes or guards rules: it
asserts no new fact.  A proof that used such a bound can now fail, and its loop needs an invariant.

**`**` (1166).**  `**` becomes `real_pow`, which only the background of the polymorphic encodings
declared, so a program with `**` under the monomorphic encoding crashed the solver.  Every encoding
now declares it once; it stays uninterpreted.  The interval rule for `**` took its bounds from the
exponent and is gone.  In the port, the declarations of `UOrdering2` and `UOrdering3` stay where
this line has them, with the polymorphic encodings.

**Builtins (1177).**  Boogie prints an application of a `{:builtin}` function as the attribute's
string, and nothing kept its own symbols from having that name: with `{:builtin "y"} c()`,
`forall y: int :: c() == y` was sent as `y == y`.  The namer now skips the names that the query's
builtins claim, and a builtin that names a symbol which Boogie cannot rename is an error.  The
names are cleared when a prover's context is reset.  Under `/cacheBackground` a restarted context
is not reset and keeps them, which is right because its declarations are the same.

Upstream's 1156, about negated float comparisons at NaN, is not included.  It changes how
negated comparisons of other types are printed too, so it could move proof costs.  A Boogie
program with floats can therefore still verify a false assertion about NaN.

The ported tests are listed in `.github/review/regressions`.

## The `where` clauses of a call's results

https://github.com/erniecohen/dafny/issues/1082: a call's desugaring is a `StateCmd` whose locals
include a temporary for each out-parameter, with the out-parameter's `where` clause.  Passification
assumed the clauses of a `StateCmd`'s locals before its commands.  That was wrong in two ways:

- The commands check the callee's precondition.  With `returns (r: int where false)`, any
  precondition verified.
- The clause was not rewritten to the current incarnations, so for a global variable it spoke of the
  value at entry to the implementation.  With `returns (r: int where g > 0)`, a call that modifies
  `g` proved `old(g) > 0`.

The assumption is gone.  The `havoc` that gives the temporaries and the modified globals their new
values follows the checks and assumes the clauses, so they still hold after the call, also when the
clauses of several out-parameters mention each other.  Only the desugaring of a call creates a
`StateCmd` with locals, so nothing else used the assumption.  The change removes assumptions and adds
none, so no program can verify that did not before, except where the solver is luckier.

Not changed: the inliner gives an inlined procedure's locals, with their `where` clauses, to the
caller, where they are assumed at entry and not only at the inlined call.  `DesugarCalls`, which
nothing in this repository calls, also moves a call's temporaries to the implementation's locals.

`Test/test2/CallWhere.bpl` covers both faults, and what must still hold after the call.
