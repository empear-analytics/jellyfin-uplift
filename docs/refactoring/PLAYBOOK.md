# Refactoring Playbook

This is a **catalogue that grows**. Apply only the recipes below. When a finding recurs that no
recipe reaches, do not stretch an existing recipe silently: add a new recipe, or amend an existing
one, in a `playbook:` commit directly before the step that needs it (see *Growing the catalogue*),
or stop and report. Until 2026-12-11 (phase 1 of the campaign) the catalogue was closed; the
recipes split out of Recipe E that day are the numbered rules of phase 1, unchanged (see *Changes
to this playbook*).

Every recipe here is *behaviour-preserving*: it moves code around without changing what
the program computes. That property is what makes this campaign safe to run at scale.
The test suite catches many behaviour changes, but not all of them: roughly half of the
seeded mutants in the scope survive it (see [`test-harness.md`](test-harness.md)). The
recipes are the protection; the tests are the backstop.

---

## The three rules

1. **One recipe, one method, one commit.** Never combine two recipes in one commit. One
   commit may apply the same recipe several times within the same method, for example two
   extractions from one method. Two exceptions to "one method": Recipe D across several
   methods (see Recipe D), and any other single recipe applied the same way to several
   methods **of one file** when no single application scores `UP` but together they do (each
   alone `FLAT`, never `DOWN`). Measure each application alone first and say so in the commit
   message, which lists the methods; every check runs on the combined change. A pair of steps of
   two different recipes in one file, each alone `FLAT` and together `UP`, may also be one commit,
   with the message naming both recipes. Never more than two recipes in one commit.
2. **Re-measure after every step, before committing it.** If the Code Health score did not
   improve, revert. A step that raises the score but brings a smell category new to the file,
   makes an already flagged method worse, or creates a method with *Excess Number of Function
   Arguments*, is reverted too (verdict `WORSE`).
3. **When in doubt, stop and report.** An unfinished task is fine. A silently broken
   media server is not.

---
## Absolutely forbidden

These will change behaviour, or break code outside this file, and must never appear in a
campaign commit:

- Changing any numeric literal, string literal, character literal, or enum member value.
- Changing arithmetic (`+ - * / %`), bit operations, or shifts.
- Changing a comparison operator, including `<` to `<=`. The one exception is the exact
  logical complement a guard clause needs (Recipe G).
- Reordering statements that have side effects (assignments, I/O, method calls, `await`).
- Changing types, including width (`int` to `long`), signedness, nullability (`string` to
  `string?`), and collection types (`List<T>` to `IReadOnlyList<T>`).
- "Fixing" a bug you spot. **Report it, leave it.** The campaign preserves behaviour,
  including behaviour that looks wrong.
- Deleting code that looks dead. It may be reached through dependency injection, reflection,
  a plugin, or an HTTP request.
- Touching a static data table (`static readonly` arrays, dictionaries and sets of
  constants). They are out of scope entirely.
- Renaming, removing, or changing the signature or accessibility of any member that is not
  `private`. Public and protected members of `MediaBrowser.Controller` and `MediaBrowser.Model`
  are plugin API; other non-private members may be called from other projects or from tests.
- Renaming or changing the internal members the existing tests call (listed in your task
  file). Keep each one; you may move its body.
- Modifying anything under `tests/`.

---
## Recipe E - Extract Method

**Use when:** CodeScene reports *Bumpy Road Ahead* (a method with several separate
blocks of nested logic). Each "bump" is a missing method.

**How:**

1. Find one nested block. It usually already has a comment or a blank line around it.
2. Cut it into a new `private` method, placed after the current one (StyleCop wants
   private members after public ones). Make it `static` if it uses no instance members.
3. Pass in every variable it reads as a parameter. Return the single value it produces.
4. If the block writes to more than one outer variable, **skip it** and move to the next
   bump. Do not invent `out` parameters or tuples. The one exception is Recipe XR (a result
   struct), under its conditions.
5. If the block contains `await`, the new method is `async` and the call is awaited where
   the block was. Keep every `.ConfigureAwait(false)` exactly as it was.
6. **A block that sets a flag only on some paths** (`changed = true;` inside an `if`) still
   produces a single value. Pass the flag in and return it:
   `changed = FillParentIndexNumber(episode, changed);`. The new method starts from the value
   passed in, so a path that does not set the flag returns it unchanged.
7. If the block reads a nullable value that the code before it has checked, see
   [Nullable flow analysis](#nullable-flow-analysis-recipes-e-and-p).
8. **The block need not be nested.** A run of consecutive statements that forms one step
   (a log call, building one string, computing one value) may be extracted under the rules
   above when it produces a single value or none. Keep the statements and their order as they
   were. This is allowed because a single complex statement can carry the complexity (for
   example many `??` operators); the step must still score `UP`. When the block calls a local
   function of the method, the new method is itself a local function, declared next to the one it
   calls (a private method cannot reach a local function); it takes the values it reads as
   parameters, as a private method would.

**Shapes these steps do not cover** have recipes of their own. Until 2026-12-11 they were
numbered rules of this recipe; their text is unchanged:

| Shape | Recipe | Phase 1 |
| --- | --- | --- |
| a tail of the method whose every path returns or throws | ET | rule 7 |
| a block in a loop that ends some paths in `continue` | CI | rule 10 |
| a suffix of the arms of a large `switch` | SS | rule 11 |
| a block that needs more than four values (a context struct) | CX | rule 12 |
| the tail of an `if` / `else if` chain | XL | rule 13 |
| a private method with too many parameters (a parameter object) | PO | rule 14 |
| a block that writes two or three locals read later (a result struct) | XR | rule 15 |
| a block that either leaves the method or falls through (an exit helper) | EH | rule 16 |
| a block that writes locals read later and also returns early from the method (a result struct with an exit flag) | XF | - |
| stacked case labels that do nothing (an `or` pattern) | OR | rule 17 |

**Before:**

```csharp
public void UpdateJob(TranscodingJob job)
{
    // ... other work ...
    if (job.HasExited)
    {
        if (job.ActiveRequestCount > 0)
        {
            job.ActiveRequestCount--;
            if (job.ActiveRequestCount == 0)
            {
                job.StartKillTimer(OnKillTimer);
            }
        }
    }
}
```

**After:**

```csharp
public void UpdateJob(TranscodingJob job)
{
    // ... other work ...
    ReleaseExitedJob(job);
}

private void ReleaseExitedJob(TranscodingJob job)
{
    if (!job.HasExited)
    {
        return;
    }

    if (job.ActiveRequestCount <= 0)
    {
        return;
    }

    job.ActiveRequestCount--;
    if (job.ActiveRequestCount == 0)
    {
        job.StartKillTimer(OnKillTimer);
    }
}
```

Name the new method for **what it does**, not where it came from. `ReleaseExitedJob`,
not `UpdateJobPart2`.

---
## Recipe G - Guard Clauses

**Use when:** CodeScene reports *Deep, Nested Complexity* (nesting depth 4 or more).

**How:** invert the outermost condition and return early (in a loop body, `continue`).
Repeat until the main body sits at one level of indentation. This is the highest-value
recipe in the campaign - it is mechanical, and it directly attacks the smell that
correlates most strongly with defects.

**Before:**

```csharp
if (stream is not null)
{
    if (stream.Type == MediaStreamType.Audio)
    {
        if (stream.Channels > 0)
        {
            DoTheRealWork(stream);
        }
    }
}
```

**After:**

```csharp
if (stream is null)
{
    return;
}

if (stream.Type != MediaStreamType.Audio)
{
    return;
}

if (stream.Channels <= 0)
{
    return;
}

DoTheRealWork(stream);
```

**Careful:** if the method returns a value, every guard must return the *same* value the
original code would have produced by falling through. Read the end of the method before
you start. If you cannot tell what it falls through to, skip the method and report it.

The complement must be exact. `x > 0` becomes `x <= 0`; a nullable comparison such as
`stream.Channels > 0` with `int? Channels` is **not** the complement of `<= 0` (both are
false for `null`), so write `!(stream.Channels > 0)` instead.

An `if (c) { A } else { B }` whose `else` is the last statement may also be flipped:
`if (!c) { B-with-its-own-return }` followed by `A` unwrapped, where the guard repeats the
return value the fall-through produced. Locals declared in both branches now share one scope;
rename them only when the compiler requires it, and say so in the commit message.

---
## Recipe P - Named Predicate

**Use when:** CodeScene reports *Complex Conditional* or *Complex Method* driven by
compound boolean expressions.

**How:** move the expression into a `private static bool` method (or `private bool` if it
needs instance members) whose name states the intent. This usually needs no other change,
and it is the safest recipe in the catalogue.

The expression need not be built from `&&` and `||`: a boolean expression that carries its
complexity in `??`, `?:` or `?.` operators (for example `IsBitrateLimitExceeded(item,
options.GetMaxBitrate(true) ?? 0)`) is a predicate too. The step must still score `UP`.

**Before:**

```csharp
if (stream.Type == MediaStreamType.Audio && stream.Channels > 2 && !stream.IsExternal && string.IsNullOrEmpty(stream.Language))
{
    ...
}
```

**After:**

```csharp
private static bool IsUnlabelledSurroundTrack(MediaStream stream)
{
    return stream.Type == MediaStreamType.Audio && stream.Channels > 2 && !stream.IsExternal && string.IsNullOrEmpty(stream.Language);
}

if (IsUnlabelledSurroundTrack(stream))
{
    ...
}
```

Copy the expression **character for character**. Do not "simplify" the boolean algebra,
and do not reorder the operands - `&&` and `?.` short-circuit, so reordering can change
which side effects run and can introduce null dereferences.

The predicate may take **only a leading run of the terms** of an `||` or `&&` chain, with the
remaining terms staying at the call site in their original order (`P(a || b || c) || d`): both
operators are associative and short-circuit left to right, so the order of evaluation is the same.
Never take a run from the middle or the end of the chain.

If the build then fails with CS8602 or CS8629, because the code after the condition relied
on a null check inside it, see
[Nullable flow analysis](#nullable-flow-analysis-recipes-e-and-p).

**An `out` variable the expression assigns only on some paths** (`TryParse(a, out x) &&
TryParse(b, out y) && ...`) fails to compile as an `out` parameter with CS0177, because the
compiler wants every `out` parameter assigned on every path. The predicate then starts with one
statement `x = default;` for each such parameter and returns the expression unchanged. The caller
reads the `out` variables only where it read them before, after the condition is true, so the
values are the same:

```csharp
private static bool TryParseDimensions(string[] parts, out int w, out int h)
{
    w = default;
    h = default;
    return parts.Length == 2 && int.TryParse(parts[0], out w) && int.TryParse(parts[1], out h) && w > 0 && h > 0;
}
```

**A pattern variable in the condition.** A condition `A && x is T t && R(t)` (or `x is T t && R(t)`),
where `T` is a class or an interface and `t` is read after the condition (in the `if` body), cannot
lose its terms to a plain predicate. It may become `A && IsFoo(x, out var t)` with

```csharp
private static bool IsFoo(BaseItem x, [NotNullWhen(true)] out T? t)
{
    t = x as T;
    return t is not null && R(t);
}
```

and a guarded prefix `G && e is T t` (where `e` may only be evaluated when `G` holds, such as
`parents.First()` after `parents.Count == 1`) may become `TryFoo(..., out var t)` with
`t = G ? e as T : null; return t is not null;`. For a class or interface, `x is T t` is exactly
`(t = x as T) is not null`; the terms keep their order and short-circuit as before, so the same
expressions run in the same cases. `x` and `e` are copied character for character, `R` likewise.
Only for reference types `T` (never a struct or `T?` of a struct), and only when `t` is not assigned
after the condition. In a file with `#nullable disable`, write `out T t` without `?` (CS8632).

**A predicate that calls a local function.** When the expression calls a local function of the
method, the predicate is a local function too, declared next to the one it calls, taking the
values it reads as parameters. A private method cannot reach a local function.

**An `out` variable the expression already declares** becomes an `out` parameter of the predicate,
when the code after the condition uses it. This is not the invented `out`
parameter Recipe E forbids: the expression had it already. Declare it as an `out` parameter
of the predicate and pass it with `out var` at the call site. Inside the predicate, the
declaration `out var x` becomes `out x`, because it now assigns the parameter; every other
character of the expression stays as it was:

```csharp
// Before
if (tags.TryGetValue(key, out var val) && (DateTime.TryParse(val, out var dateTime) || DateTime.TryParseExact(val, "yyyy", null, DateTimeStyles.None, out dateTime)))
{
    return dateTime;
}

// After
if (tags.TryGetValue(key, out var val) && IsParsableDate(val, out var dateTime))
{
    return dateTime;
}

private static bool IsParsableDate(string val, out DateTime dateTime)
{
    return DateTime.TryParse(val, out dateTime) || DateTime.TryParseExact(val, "yyyy", null, DateTimeStyles.None, out dateTime);
}
```

---
## Nullable flow analysis (Recipes E and P)

This section applies equally to the recipes split from Recipe E (ET, CI, SS, CX, XL, PO, XR, EH
and OR), and to the later recipes that move code into a new method (EF among them), which move code the
same way.

The build treats nullable warnings as errors. Moving a null check into a predicate, or moving
code away from the check that guards it, hides that check from the compiler: CS8629
(`Nullable value type may be null`) or CS8602 (`Dereference of a possibly null reference`).
Three changes are allowed to make such a step compile. Nothing else is: never add `!`, never
add a null check, never change a type.

**1. A null check on a parameter of the predicate.** When the predicate's expression checks
one of its own parameters (`bitrate.HasValue && ...`, `dvProfile is null || ...`), mark that
parameter with `[NotNullWhen(...)]` from `System.Diagnostics.CodeAnalysis`:

- `[NotNullWhen(true)]` when the predicate can return `true` only if the parameter is not null
  (`x.HasValue && ...`, `x is not null && ...`);
- `[NotNullWhen(false)]` when it can return `false` only if the parameter is not null
  (`x is null || ...`, `!x.HasValue || ...`).

The attribute is read only by the compiler. The expression stays character for character.

```csharp
if (IsLossyAudioBitrate(bitrate, codec))
{
    args += " -ab " + bitrate.Value.ToString(CultureInfo.InvariantCulture);
}

private static bool IsLossyAudioBitrate([NotNullWhen(true)] int? bitrate, string codec)
{
    return bitrate.HasValue && !EncodingHelper.LosslessAudioCodecs.Contains(codec, StringComparison.OrdinalIgnoreCase);
}
```

**2. A member path checked before the moved code.** When the moved expression or block reads
a path such as `state.VideoRequest` that the code before it has already checked for null
(`if (state.VideoRequest is null) { return; }`), pass that path as its own parameter, with its
non-nullable type, and replace exactly that path by the parameter's name inside the moved code.
Every other character stays as it was. Only when all of these hold:

- the moved code only reads the path; it never assigns to it or to any part of it;
- the path is a field or a property whose getter has no side effects (read its definition;
  a computed getter that only reads is fine);
- nothing between the check and the call can change the path.

```csharp
// Before, after `if (state.VideoRequest is null) { return; }`
if (state.VideoRequest.VideoBitRate.HasValue && state.VideoRequest.VideoBitRate >= sourceBitrate)

// After
if (IsRequestedBitrateAtLeastSource(state.VideoRequest, sourceBitrate))

private static bool IsRequestedBitrateAtLeastSource(VideoRequestDto videoRequest, int sourceBitrate)
{
    return videoRequest.VideoBitRate.HasValue && videoRequest.VideoBitRate >= sourceBitrate;
}
```

**3. A property of an object, null-checked inside the expression.** When the expression checks
a nullable-valued property of an object (`state.VideoStream.Level.HasValue`) and the code after
the condition reads that property's `.Value`, move only the part that checks the property, and
pass the property as a parameter marked `[NotNullWhen(true)]` (or `[NotNullWhen(false)]`, as
in rule 1):

- the leading terms of the expression that guard the object itself (`state.VideoStream is not
  null &&`) **stay at the call site, unchanged and first**, so the property is read only when
  the guard allows it, exactly as before;
- the terms that move are the remaining terms of the same `&&` (or `||`) chain, character for
  character, except that the property path is replaced by the parameter's name;
- the property is read with no side effects (read its getter), as in rule 2;
- if the expression has no guard term (the object cannot be null at that point), the whole
  expression moves with the property as a parameter.

```csharp
// Before
if (EncodingHelper.IsCopyCodec(state.OutputVideoCodec)
    && state.VideoStream is not null
    && state.VideoStream.Level.HasValue
    && state.VideoStream.Level > 150)
{
    use(state.VideoStream.Level.Value);
}

// After
if (EncodingHelper.IsCopyCodec(state.OutputVideoCodec)
    && state.VideoStream is not null
    && IsLevelAbove150(state.VideoStream.Level))
{
    use(state.VideoStream.Level.Value);
}

private static bool IsLevelAbove150([NotNullWhen(true)] int? level)
{
    return level.HasValue && level > 150;
}
```

The step is kept only if it still scores `UP`: a smaller conditional that leaves the guard
terms behind may not lower the method's complexity enough.

Still not covered, so still reported: an `out` argument that writes to an existing variable, and a
pattern variable (`is Video video`) that the code after the condition uses. (An `out` variable the
expression assigns only on some paths is covered by Recipe P, `x = default;`.)

---
## Recipe D - Deduplicate

**Use when:** CodeScene reports *Code Duplication*.

**How:** only when the blocks are **identical or differ by a single value**. Extract one
`private` helper and pass the differing value as a parameter. If they differ in two or
more places, leave them alone - forcing a shared abstraction over near-miss duplicates is
how behaviour gets broken.

**A duplicate spread over several methods** is deduplicated in one commit, for every copy
at once: removing one copy at a time leaves the others flagged, so no single step can
score UP. The copies must still be identical or differ by a single value.

**An identical copy CodeScene does not report** may also call the helper (or predicate) that
an earlier step extracted from the same file, instead of getting a second helper with the same
body. The copy must be identical to the helper's body, character for character, apart from
the names of the variables passed in. The helper may also live in **another part of the same
partial class**, when it is `private` (or already as accessible as the code that will call it:
never widen it) and its body, read in its own file, is identical to the copy. Run the guard with
`--dedup` over the file you change, **and `--together` with the file that holds the helper** (the
guard otherwise sees the helper's literals only in the other file and rejects the step); a literal
that only the removed copy carried must still occur in the class.

**Copies that differ in a single value, without a duplication report.** Blocks or loops that
are identical except for one constant or enum member (three `foreach` loops that differ only in
a `PersonKind` value) may be merged into one `private` helper that takes that value as a
parameter, even when CodeScene reports no *Code Duplication*. The step must still score `UP`,
and the other conditions of this recipe hold: the copies are identical character for character
apart from that one value and the names of the variables passed in, and each call site passes
the value its copy used. The value moves from the body to the call sites, so the guard is run
with `--dedup` and every value must still occur.

**Copies that differ in two values.** Copies identical character for character except for two
values (a base path and a log-message literal) may be merged into one `private` helper that takes
those two values as parameters, when the helper has at most four parameters in all and each call
site passes the values its own copy used. The values move to the call sites, so the guard runs
with `--dedup` and every value must still occur. Three or more differing values stay as they are.
**A logging message template is never one of the values:** analyzer CA2254 requires a constant
template at every logging call site, so a helper that takes the template as a parameter fails the
build. When the copies differ in a log template, share only the part without the log call (for
example the GUID formatting and the path join) and keep each log call, with its own literal, in
its copy.

**Copies that differ in three values.** Copies identical character for character except for three
values (a provider and two tag-name literals; a first name, a second name and an image type) may be merged
into one `private` helper that takes those three values as parameters, when the helper has at most four
parameters in all (the three values and one more variable that the copies share) and each call site passes
the values its own copy used. A copy that needs more than one shared variable stays as it is, unless the
shared variables first travel in a context struct (Recipe CX). The values move to the call sites, so the
guard runs with `--dedup` and every value must still occur; the log-template rule of the two-value form
applies. Four or more differing values stay as they are. The context struct and the merge may be one commit when the struct has no other user (two `Recipe:` trailers, D and CX); the guard runs with `--dedup`. *Added 2026-12-18: see the changes table.*

**Branches that differ in one value.** When the two branches of one `if` / `else` are identical
character for character except for one value (the needle searched for, a prefix, a limit), the
value is chosen first and one copy of the body stays:

```csharp
var searched = shortAttr.Length > 0 ? shortAttr : attribute;
attributeIndex = subStr.IndexOf(searched, StringComparison.OrdinalIgnoreCase);
attributeEnd = attributeIndex + searched.Length;
```

Only when the condition and both values are free of side effects (each is evaluated once either
way), the branches are the only two (`if` and `else`, no `else if`), and the new local has a name
not used in the method. Both values stay in the code, so the guard runs with `--dedup` and every
literal must still occur. The step must score `UP`. It does not lower cyclomatic complexity (CodeScene
counts the `?:` as a branch, like the `if` it replaces); it helps only where it removes nesting: when
each branch holds a nested conditional (`if (q) { if (!a) return true; } else { if (!b) return true; }`
becomes `if (!(q ? a : b)) return true;`), or when the `if` / `else` itself sits inside another block.

**Copies that differ only in a type** (the same body, once for `int` and once for `double`)
become one generic `private` helper. Its constraints provide exactly the operations the copies
use and nothing else (for example `IEquatable<T>` for `.Equals`, `IComparisonOperators<T, T,
bool>` for `>=` and `<=`). The body stays character for character. Only when every operation
resolves, for each of the original types, to the same member it called before: `IEquatable<T>.Equals`
is `int.Equals(int)` and `double.Equals(double)`, and the operator interfaces are the types' own
operators. Anything that would need a conversion, a cast or a different overload is not covered.

```csharp
private static bool Compare<T>(ProfileCondition condition, ProfileConditionType conditionType, T currentValue, T expected)
    where T : IEquatable<T>, IComparisonOperators<T, T, bool>
```

**Copies that differ in a type and in the one method they call** (six `TryGet*` readers: the same
`IsDBNull` guard, then `result = reader.GetInt32(index)` against `reader.GetInt64(index)`). One generic
`private` helper takes the reader, the index, the `out` result and a `static` lambda that makes the one call:
`private static bool TryReadValue<T>(SqliteDataReader reader, int index, out T result, Func<SqliteDataReader, int, T> read)`.
The helper keeps the guard character for character (`result = default!;` for the generic type, where each copy had
`default` of its own type, the same value), and each copy becomes `=> TryReadValue(reader, index, out result, static (r, i) => r.GetInt32(i));`.
Only when the copies are identical apart from the type and that one call, each lambda makes exactly the call its copy
made (same member, same overload, same arguments, nothing captured, so `static`), the helper has at most four
parameters, and each public signature stays as it was. The guard runs with `--dedup`.

**An identical lookup-and-guard prefix** (the Try-helper form named in the changes table on
2026-12-20, written out). Two or more methods that start with the same lookups, each followed by
`if (x is null) { return <the same value>; }`, and then go different ways, may share one `private`
`bool TryFoo(<inputs>, [NotNullWhen(true)] out T1? x, [NotNullWhen(true)] out T2? y)` that holds the
lookups in their order: each `out` is assigned (a default where the helper returns early, never evaluated
before an earlier guard would have returned) before the test on it, `x = null`-style defaults go
where the helper returns early, `[NotNullWhen(true)]` only on an `out` whose `is null` guard the original had, a parameter the prefix assigns is assigned inside the helper (its
callers must not read it afterwards), and it returns `false` where a guard returned. Each method
starts with `if (!TryFoo(args, out var x, out var y)) { return <the same value>; }`. Only when every
lookup keeps its order and arguments, each guard's `return` value is the same in all copies, no caller
reads an assigned parameter later, the helper has at most four parameters, and it is not `async`. *Written out 2026-12-20.*

**The one call is a statement on a field or on `this`** (three controller actions that look a plugin up,
return `NotFound()` when it is missing, call `_pluginManager.EnablePlugin(plugin)`,
`_pluginManager.DisablePlugin(plugin)` or `_installationManager.UninstallPlugin(plugin)`, and return
`NoContent()`). The helper is a `private` instance method that takes the `Action<T>` and keeps everything else
character for character; each copy becomes `return Helper(args, plugin => <the statement>);`. The lambda
here captures `this`, so it is not `static` (the rule above for a `static` lambda is for helpers that
need no instance), and it makes exactly the call its copy made, once, after the same guard.
Only when the statement is the single differing one and returns `void` (an expression lambda converted
to `Action<T>` would silently discard a returned `Task` or value), contains no `await`, no `ref` or `out`
local and no captured mutable local, nothing else is captured, the helper has at most
four parameters, and every public signature stays as it was. *Added 2026-12-20: see the changes table.*

**Identical blocks that each return from the method on one path.** Two or more blocks identical
character for character apart from one value (the directory searched), each of the form `if (v is not null)
{ <statements>; if (<cond>) { return <expr>; } }` and falling through otherwise, may become one `private
static bool TryFoo(<the value>, <the inputs they read>, out <T> result)` that holds the block: it starts with
`result = default;`, each `return <expr>;` becomes `result = <expr>; return true;`, and the end returns
`false`. Each block becomes `if (TryFoo(v, ..., out var first)) { return first; }`, with a new name per
call site, in the order of the blocks, so every effect (a lookup between the blocks, say) happens when
it did. Only when the blocks are the only statements of their kind in sequence (no statement between
two blocks other than ones the original also had), `<expr>` is the same expression in every block, and
the helper has at most four parameters. The value passed in moves to the call sites, so the guard runs
with `--dedup`. *Added 2026-12-20: see the changes table.*

Removing a copy removes its literals, so check this recipe with
`python tools/refactor_guard.py --dedup <file>`: a literal may occur fewer times, as long as
it still occurs, and no value new to the file may appear.

---
## Recipe S - Split File

**Use when:** CodeScene reports *Lines of Code in a Single File* or *Number of Functions in a
Single Module*, or when Recipe E or P steps score `DOWN` or `WORSE` only because they would
bring *Number of Functions in a Single Module* or *Overall Code Complexity* (the average
complexity of the file's methods: one more method pushes it over, and every later step then
scores `DOWN`).

**Also when CodeScene reports *Low Cohesion*:** the file holds groups of members that share no
field and do not call each other (in a controller: the actions of separate route families, or the
actions and the private helpers that only another part of the class calls). Move one such group per
commit, so that the members left in the original are connected; the grouping rules below apply
unchanged (at most two groupings tried for a step, the original must score `UP`). *Added 2026-12-21:
see the changes table.*

**Never the first recipe.** Work through the task's steps once first; the file often drops
below the limit without a split. Split when the remaining steps stall on the file's size or
on those file-level smells.

**A split has a floor.** Some groupings bring *Low Cohesion* instead of clearing the smell
(R2-03). Try at most two groupings; keep the first one under which the original file scores
`UP`. If none does, revert and report the file as blocked. **Exception, up to four new files:** a
file may be split into up to four new files in one commit when the methods move unchanged and the
original and every new file then carry no smell other than those that only a public API change could
remove (a frozen constructor or public signature); measure as many groupings as needed to find such
a packing. *Overall Code Complexity* was measured on 2026-10-21: it is flagged when a file has at
least seven functions and their mean cyclomatic complexity is above 4.0 (exactly 4.0 passes; six or
fewer functions are never flagged); `partial` regex declarations do not count. Pack the heaviest
methods into files of six or fewer functions, and balance the others below a mean of 4.0.

**A split that is `FLAT` may be kept when it enables a step.** A file can sit just below a
file-level smell (*Overall Code Complexity*, *Code Duplication* that the extra methods would
reveal, *Primitive Obsession*): then a split scores `FLAT`, and so does every extraction before it,
but after the split the extractions score `UP`. Keep such a split (never one that scores `DOWN`)
only as a pair: apply the split, then the best step on top of it, and measure both against the score
**before the split**. If the pair scores `UP` against that score, commit the split first
(commit message: `split ... (FLAT, enables <step>)`), then the step, each after its own four checks
(the guard `--together` for the split). If the step scores `UP` only against the split's own score
and not against the score before the split, revert both. The split moves members only and widens
nothing, so this exception adds no behaviour risk. *Primitive Obsession* counts as a file-level smell
here, like *Overall Code Complexity*.

**A split that moves a blocked method.** When the step that would remove a method's smell (Recipe E, ET,
EH, P, SS, PO or another extraction) scores `FLAT`, `DOWN` or `WORSE` in place only because it brings or
reveals a file-level finding of the file (*Overall Code Complexity*, *Primitive Obsession*, *String Heavy
Function Arguments*, *Low Cohesion*, or *Code Duplication* between the new helper and other methods of the
file), that method, with the private members only it uses, may move to a new file first, so that the step
can be applied there. Measure the step in place first and say in the split's commit message what it
brought. The original must score `UP`, and the blocked step, applied in the new file afterwards, must score
`UP` there (measure it before committing the split); if it does not, revert the split: a split that only
moves a smell from one file to another is not kept. The split is checked as any other (`--together`). *Added
2026-12-21: see the changes table.*

**After the split, keep going.** Work the remaining steps, and retry the steps that were
`FLAT`, `DOWN` or `WORSE` before the split, on whichever file now holds each method. Measure
each later step on the file it changes.

**How:**

1. Group methods that share a private field or an obvious theme.
2. Mark the class `partial` (if it is not already) and move that group to a new file
   beside the original, named `<ClassName>.<Theme>.cs`.
3. Move members only; the class, its namespace, its fields and the moved members'
   accessibility stay exactly as they were. The new partial declaration carries no attribute: class-level
   attributes stay on the original declaration only (in a controller, a second `[Route]` would add a
   second route prefix, a second `[Authorize]` a second policy).
4. Re-run `dotnet build Jellyfin.sln` and confirm the analyzers accept the new file.
5. Check the literals of the original and the new files as one unit:
   `python tools/refactor_guard.py --together <original> <new files>`.
6. Keep the split when the original file scores `UP`. On `WORSE`, `FLAT` or `DOWN`, try
   another grouping, or revert. Measure each new file with
   `python tools/codehealth_check.py <new file>` and list its score in your report.

The new files are part of the campaign's scope from then on. When you report a score for a
file you split, give the original file's score and each new file's score.

Do not split a file if it would require making a `private` member `internal` or `public`,
or moving members to another class. Widening accessibility is a behaviour change in the
sense that matters here: it changes what the rest of the program can reach.

---
## Recipe ET - Extract a Tail That Ends the Method

**Use when:** CodeScene reports *Bumpy Road Ahead*, *Complex Method* or *Large Method*, and the
bumps or branches stand in the last statements of the method: a loop followed by the final
`return`, a chain of `if (...) { return X; }` statements followed by a final `return` or `throw`,
or a nested block that returns on every path.

**Not covered by:** Recipe E, whose block falls through to the statement after it and returns at
most the single value it produces; Recipe XL, which moves the last branches of one `if` / `else if`
chain wherever the chain stands; Recipe EH, whose block falls through on some of its paths.

**How:**

1. Take the tail: the last statements of the method body, whose every path ends in `return` or
   `throw`. A tail that moves only part of a chain moves the last statements of the chain, never a
   middle part.
2. Move it to a new `private` method, placed as in Recipe E step 2. Every statement of the tail
   moves unchanged, in the same order, so the checks are made in the same order as before.
3. Pass in every variable it reads (Recipe E step 3).
4. A variable the tail assigns before it reads it, and that nothing outside the tail reads (nothing
   can: the tail ends the method), is declared inside the new method with its original type, for
   example `string args = ...;` where the original had `args = ...;`. If the tail reads the
   variable's earlier value, pass it in as for any other variable.
5. The call becomes `return M(...);`.

**Only when:** the tail does not assign an `out` or `ref` parameter of the original method, and it
contains no `yield`.

**Before** (`EncodingHelper.VaapiFilters`, `GetVaapiVidFilterChain`):

```csharp
if (UseLegacyHwPipeline(isSwDecoder, isSwEncoder, isVaapiOclSupported))
{
    var swFilterChain = GetSwVidFilterChain(state, options, vidEncoder);

    if (!isSwEncoder)
    {
        var newfilters = new List<string>();
        // ...
        return (mainFilters, swFilterChain.SubFilters, overlayFilters);
    }

    return swFilterChain;
}
```

**After:**

```csharp
if (UseLegacyHwPipeline(isSwDecoder, isSwEncoder, isVaapiOclSupported))
{
    return GetVaapiLegacyVidFilterChain(state, options, vidEncoder, isSwEncoder);
}

private (List<string> MainFilters, List<string> SubFilters, List<string> OverlayFilters) GetVaapiLegacyVidFilterChain(EncodingJobInfo state, EncodingOptions options, string vidEncoder, bool isSwEncoder)
{
    var swFilterChain = GetSwVidFilterChain(state, options, vidEncoder);

    if (!isSwEncoder)
    {
        var newfilters = new List<string>();
        // ...
        return (mainFilters, swFilterChain.SubFilters, overlayFilters);
    }

    return swFilterChain;
}
```

**Careful:** Recipe E's steps on `await` (5) and on nullable values (7) apply here too.

**Evidence:** build, tests, guard.

**Provenance:** 2026-10-17, as rule 7 of Recipe E: first a trailing loop with its final `return`
(R03 `SavePeopleMetadataAsync` and `FillMissingEpisodeNumbersFromPath`; R02
`SelectMostEfficientSubtitleStreamIndex` and `SelectFirstSupportedContainer`, landed in part 3,
#11), generalised the same day to any tail that returns on every path (R07
`GetPlaylistAudioCodecs`, R2-05 `GetOutputFileExtension`, R2-08 `GetPathProtocol` and others).
Adopted by the campaign owner. Made a recipe of its own on 2026-12-11, text unchanged (Claude Code,
Claude Opus 5.5).

---
## Recipe CI - Extract Block Returning Whether It Continued

**Use when:** CodeScene reports *Bumpy Road Ahead*, *Deep, Nested Complexity* or *Complex Method*
on a method whose bump is a block inside a loop body, in which some paths end in `continue` and
the others fall out of the block.

**Not covered by:** Recipe E, which cannot move a `continue`; Recipe XR (its `Skipped` form),
which is for a block that also writes locals read after it; Recipe EH, whose block leaves the
method with `return`. A block that mixes `continue` with `return` is covered only by Recipe EH's
third form, as the last statement of a loop body.

**How:**

1. Move the block to a method that returns `bool`.
2. Each `continue;` that targeted the enclosing loop becomes `return true;`.
3. The end of the block becomes `return false;`.
4. The call site is `if (Helper(...)) { continue; }`.
5. Every other statement moves unchanged, in the same order.
6. A `switch` statement of the block's own is allowed: its `break`s stay as they are, and each
   `continue;` inside it becomes `return true;`.
7. If the block contains `await`, the method is `async Task<bool>`.

**Only when:** the block contains no loop of its own, no `return` or `yield`, and no `break` that
leaves anything but a `switch` inside the block, and it assigns no local variable that is read
after the block (it may change objects it is passed, such as a list, as Recipe E step 8 allows).

**Before** (`ProbeResultNormalizer.Itunes`, `ReadPlistRoot`):

```csharp
while (!reader.EOF && reader.ReadState == ReadState.Interactive)
{
    if (reader.NodeType == XmlNodeType.Element)
    {
        switch (reader.Name)
        {
            case "dict":
                if (reader.IsEmptyElement)
                {
                    reader.Read();
                    continue;
                }

                using (var subtree = reader.ReadSubtree())
                {
                    ReadFromDictNode(subtree, info);
                }

                break;
            default:
                reader.Skip();
                break;
        }
    }
    else
    {
        reader.Read();
    }
}
```

**After:**

```csharp
while (!reader.EOF && reader.ReadState == ReadState.Interactive)
{
    if (ReadPlistNode(reader, info))
    {
        continue;
    }
}

private bool ReadPlistNode(XmlReader reader, MediaInfo info)
{
    if (reader.NodeType == XmlNodeType.Element)
    {
        switch (reader.Name)
        {
            case "dict":
                if (reader.IsEmptyElement)
                {
                    reader.Read();
                    return true;
                }

                // ... unchanged ...
        }
    }
    else
    {
        reader.Read();
    }

    return false;
}
```

**Careful:** Recipe E's step on nullable values (7) applies here too.

**Evidence:** build, tests, guard. Adopted after compiling under warnings as errors and comparing
with the original on 20,000 random inputs.

**Provenance:** 2026-10-18, as rule 10 of Recipe E (blocked: `ApplyTranscodingConditions`, ten
case guards; `ProbeResultNormalizer.Itunes`, R3-19); a `switch` inside the block added the same
evening (`ReadFromDictNode`, `ReadPlistRoot`, `ReadValueArray`, R4-33; `ApplyTranscodingConditions`,
R4-02). Adopted by the campaign owner. Made a recipe of its own on 2026-12-11, text unchanged
(Claude Code, Claude Opus 5.5).

---
## Recipe SS - Split a Switch at a Suffix of Its Arms

**Use when:** CodeScene reports *Complex Method* (or *Large Method*), and much of the complexity is
one large `switch` expression or `switch` statement, such as a mapping switch.

**Not covered by:** Recipe E, which moves a whole block, so a switch moved whole stays a *Complex
Method* in its new method; Recipe OR, which removes stacked labels that do nothing instead of moving
labels that do work.

**How:**

1. Choose the split point and measure it: a helper with more than about five sections can stay a
   Complex Method.
2. **A `switch` expression.** The last arms of the switch, together with its discard arm, move to a
   new method that returns the switch expression of those arms; the original keeps its first arms
   and gets the discard arm `_ => Helper(x)`. The arms keep their order, guards (`when`) and
   patterns, so the first matching arm is the same as before, and the original's discard arm
   (including a `throw`) moves unchanged into the helper.
3. **A `switch` statement whose sections end in `return`** (or `throw`): the last sections, together
   with `default:`, move to a new method holding a `switch` statement of those sections, and the
   original's `default:` becomes `default: return Helper(x);`.
4. **A `switch` statement whose sections end in `break`** (no `return`): the last sections, with
   `default:`, move to a helper holding a `switch` statement of those sections, each section keeping
   its `break`, and the original's `default:` becomes `default: Helper(x); break;`.
5. **Mixed sections.** When the switch statement is directly followed by `return v;` as the last
   statement of the method (`v` a constant, or a local the switch does not assign), its sections may
   end in `return` or in `break`: a suffix of whole sections, with `default:`, moves to a helper
   holding a switch of those sections, each keeping its `return` or `break`, and the helper ends
   with the same `return v;`; the original's `default:` becomes `default: return Helper(x);`.
6. A single section of that switch may also move on its own: `case X: return HelperX(...);`, the
   helper holding the section's statements unchanged, its `break` becoming the helper's final
   `return v;`.
7. When, after the move, every section left in a method (its `default:` included) ends in `return`,
   the trailing `return v;` of that method is unreachable and the compiler rejects it (CS0162 under
   warnings as errors): leave it out there. It was never reached, so no behaviour changes.

8. **A `switch` statement on constant labels** (strings, enum members, numbers; no `when` guard and no
   pattern other than a constant, labels all distinct): the order of the sections does not decide which
   one runs, so any whole sections may move, not only a suffix, including the leading ones. The sections
   that stay are written first; the helper holds the moved sections and the original's `default:`, and the
   original's `default:` becomes `default: Helper(x);` (with `break;` or `return` as the form of the switch
   requires). The moved sections keep their statements and their order among themselves. Sections that
   share a body through stacked labels move together, and no section may fall through into another.
   *Added 2026-12-18: see the changes table.*

**Only when:** never arms from the middle of a switch expression or of a switch statement with patterns or guards (rule 8 covers constant labels). Sections that fall through to each other (stacked `case`
labels) move together. Only whole sections move, and nothing after the switch depends on a section
that moved. For mixed sections, only when nothing stands between the switch and `return v;`, and no
section holds `continue` or `goto`.

**Before** (`StreamBuilder.TranscodingCases`, `TranscodingCaseIsSkipped`, mixed sections):

```csharp
switch (context.Condition.Property)
{
    // ... first sections ...
        return IsInterlacedCaseSkipped(context);

    case ProfileConditionValue.AudioProfile:
    case ProfileConditionValue.Has64BitOffsets:
    // ... a section that breaks, then sections that return ...
    case ProfileConditionValue.VideoBitDepth:
        return IsVideoBitDepthCaseSkipped(context);
    // ...
}

return false;
```

**After:**

```csharp
switch (context.Condition.Property)
{
    // ... first sections ...
        return IsInterlacedCaseSkipped(context);

    default:
        return IsUnsupportedPropertyCaseSkipped(context);
}

private static bool IsUnsupportedPropertyCaseSkipped(TranscodingCaseContext context)
{
    switch (context.Condition.Property)
    {
        case ProfileConditionValue.AudioProfile:
        case ProfileConditionValue.Has64BitOffsets:
        // ...
        default:
            return IsVideoProfileFamilyCaseSkipped(context);
    }

    return false;
}
```

The first method's trailing `return false;` is left out (step 7): every section left in it returns.

**Careful:** measure the split point; `GetTranscodeReasonForFailedCondition` (R4-23) went DOWN, 8.94
to 8.87, with both halves at cc 15-16.

**Evidence:** build, tests, guard. Each form was adopted after compiling under warnings as errors
and comparing with the original on 20,000 random inputs, including a `when` guard and a `throw` arm.

**Provenance:** 2026-10-18, as rule 11 of Recipe E, for `switch` expressions
(`DownMixAlgorithmsHelper.GuessLayoutFromChannelCount`, `GetTranscodeReasonForFailedCondition`,
`GetExtraTypeNameKey`, the `HlsCodecStringHelpers` level and profile switches); for `switch`
statements whose sections return the same evening (R4-23, R4-07, R4-02); for sections that end in
`break` on 2026-10-19 (`ApplyParam`, R4-18); for mixed sections on 2026-10-21
(`StreamBuilder.TranscodingCases.TranscodingCaseIsSkipped`, 9.41 to 9.68), with the unreachable
`return v;` left out the same day (CS0162). Adopted by the campaign owner, the later forms under
the owner's mandate. Made a recipe of its own on 2026-12-11, text unchanged (Claude Code, Claude
Opus 5.5).

---
## Recipe CX - Extract Block Taking a Context Struct

**Use when:** CodeScene reports *Bumpy Road Ahead*, *Complex Method* or *Deep, Nested Complexity*,
and the block that would fix it needs more than four values from its method, so a Recipe E step
creates a method with *Excess Number of Function Arguments* (verdict `WORSE`).

**Not covered by:** Recipe E, whose new method takes each value as a parameter; Recipe PO, which
changes the parameter list of an existing method instead of creating one; Recipe XR, for a block
that writes locals read after it (it may take a context struct for its inputs).

**How:**

1. Declare a `private readonly record struct` (`FooContext`), nested in the class at the end of the
   file that holds the method, holding the values the block reads.
2. Construct it once, with `new FooContext(...)`, immediately before the first block that uses it;
   later blocks of its family reuse it. Write the construction on one line: the score follows the
   method's line count, and a construction split over fourteen lines scored 9.46 where the same one
   on a line scored 9.52.
3. Move the whole statement that holds the block (for example the whole `if (hasSubs) { ... }`, with
   the flag as a member of the context and `state` as a plain parameter), not only its inside:
   leaving the guard at the call site keeps the nesting and the bumps.
4. Inside the moved code, each local `x` that became a member is replaced by `context.X` (the same
   name with an upper-case first letter), and nothing else changes.
5. A method may have one such struct per family of blocks that need different sets of values (for
   example the subtitle blocks, the software-decoder blocks and the hardware-decoder blocks, the
   output blocks), at most four; each struct serves one family of blocks.
6. A helper may take two structs of its method when its block needs values from both; it still has
   at most four parameters, and each struct is still constructed once, in the original method.
7. When the whole statement needs more values than fit (twelve members and three plain parameters
   beside the context, fifteen in all), the guard may stay at the call site and only the inside
   moves. Measure it: this form is allowed only when the whole statement does not fit.
8. A value used inside an interpolated string stays a plain parameter when the guard reports the
   string as changed.
9. A value that the block reads inside a lambda that a query provider translates (an Entity Framework
   `Where(m => ids.Contains(m.Id))`) is not read as `context.X` there: the helper copies it into a local of
   the same name as its first statement (`var ids = context.Ids;`), so that the lambda keeps its text and
   the provider sees the same closure variable as before. The copy reads a field of a `readonly record
   struct` and has no side effect. The member's declared type is exactly the static type of the
   original local (`List<Guid>` against `IEnumerable<Guid>` would bind `Contains` to another overload and
   change the expression tree).

**Only when:**

- the members are values the block only reads: locals that are not assigned between the struct's
  construction and the end of the block, and references (a list, the `state` object) whose contents
  the block may change, as before; never a local the block assigns;
- each struct is constructed once, immediately before the first block that uses it;
- the new method has at most four parameters, the context included, and the struct at most twelve
  members.

The struct is `private`, so no accessibility is widened.

**Before** (`EncodingHelper.VaapiFilters`, `GetAmdVaapiFullVidFiltersPrefered`):

```csharp
var subFilters = new List<string>();
var overlayFilters = new List<string>();
if (hasSubs)
{
    AddVaapiAmdSubtitleSourceFilters(context, subFilters);
    // ...
    if (isSwEncoder)
    {
        AddVulkanSwOverlayOutput(overlayFilters);
    }
    else if (isVaapiEncoder)
    {
        AddVaapiVulkanOverlayOutput(context, overlayFilters, doDeintH2645);
    }
}

return (mainFilters, subFilters, overlayFilters);
```

**After:**

```csharp
var subFilters = new List<string>();
var overlayFilters = new List<string>();
var subtitleContext = new VaapiAmdSubtitleOutputContext(hasSubs, isSwEncoder, isVaapiEncoder, doDeintH2645);
AddVaapiAmdSubtitleAndOverlayFilters(context, subtitleContext, subFilters, overlayFilters);

return (mainFilters, subFilters, overlayFilters);

private void AddVaapiAmdSubtitleAndOverlayFilters(VaapiAmdFullContext context, VaapiAmdSubtitleOutputContext subtitleContext, List<string> subFilters, List<string> overlayFilters)
{
    if (subtitleContext.HasSubs)
    {
        AddVaapiAmdSubtitleSourceFilters(context, subFilters);
        // ...
        if (subtitleContext.IsSwEncoder)
        {
            AddVulkanSwOverlayOutput(overlayFilters);
        }
        else if (subtitleContext.IsVaapiEncoder)
        {
            AddVaapiVulkanOverlayOutput(context, overlayFilters, subtitleContext.DoDeintH2645);
        }
    }
}

private readonly record struct VaapiAmdSubtitleOutputContext(bool HasSubs, bool IsSwEncoder, bool IsVaapiEncoder, bool DoDeintH2645);
```

**Careful:** Recipe E's steps apply to the moved code; the context struct is only how its inputs
travel.

**Evidence:** build, tests, guard. Adopted after compiling under warnings as errors and comparing
with the original on random inputs; the later additions are parameter plumbing that changes no
statement.

**Provenance:** 2026-10-18, as rule 12 of Recipe E (the sw-decoder, hw-scale and subtitle blocks of
`GetIntelQsvDx11VidFiltersPrefered`, `GetNvidiaVidFiltersPrefered`, `GetRkmppVidFiltersPrefered`
and the Vaapi methods, 8 to 17 shared values each; R3-05, R3-06, R3-31, R3-37, R3-38, R3-40, R2-01);
two structs per method and the whole statement the same evening (R4-09, R4-35, R4-36); two structs
in one helper, the guard left at the call site and the one-line construction on 2026-10-21 (R4-05,
R4-19); three and then four structs per method on 2026-10-21 (R6-41, R6-29, R6-42;
`GetIntelQsvDx11VidFiltersPrefered`). Adopted by the campaign owner, the later forms under the
owner's mandate. Made a recipe of its own on 2026-12-11, text unchanged (Claude Code, Claude Opus
5.5).

---
## Recipe XL - Extract the Tail of an Else-If Chain

**Use when:** CodeScene reports *Bumpy Road Ahead* or *Complex Method* on `else if` dispatch code:
a chain `if (a) { ... } else if (b) { ... } else if (c) { ... } else if (d) { ... }` whose branches
carry the bumps or the complexity.

**Not covered by:** Recipe ET, which moves the tail of the method, while the chain need not end the
method; Recipe E, which cannot move one `else if` branch on its own.

**How:**

1. Choose the last branches of the chain, from some `else if` onwards.
2. Move them to a new method. The conditions and bodies keep their order and their text, so the
   first matching condition is the same as before; a condition that is already true on the way in
   (such as a repeated test of the same value) stays as written.
3. When the branches assign a variable, it is passed in and returned, and the original gets
   `else { x = Helper(...); }`.
4. When every branch returns, the original gets `else { return Helper(...); }`.
5. The tail may also be void: when the moved branches only add to or change objects passed in (such
   as a list), and assign no local read afterwards, the new method returns nothing and the original
   gets `else { Helper(...); }`.

**Only when:** the moved branches assign or return the same single variable, change no other local
that is read afterwards, and the new method has at most four parameters.

**Before** (`EncodingHelper.VaapiFilters`, `VaapiDecoderAmdFilters`, a void tail):

```csharp
    }
}
else if (decoder.IsVaapiDecoder)
{
    // INPUT vaapi surface(vram)
    // ...
}
```

**After:**

```csharp
    }
}
else
{
    VaapiDecoderAmdHwFilters(context, decoder, mainFilters);
}

private void VaapiDecoderAmdHwFilters(VaapiAmdFullContext context, VaapiDecoderAmdContext decoder, List<string> mainFilters)
{
    if (decoder.IsVaapiDecoder)
    {
        // INPUT vaapi surface(vram)
        // ...
    }
}
```

**Careful:** it is a form of Recipe ET and Recipe E step 8, written out because it is the most
common blocker in `else if` dispatch code.

**Evidence:** build, tests, guard. Adopted after compiling under warnings as errors and comparing
with the original on 20,000 random inputs, for the value-returning and the void forms.

**Provenance:** 2026-10-18, as rule 13 of Recipe E (used already by R4-03 under rules 7 and 9 on
`GetEncoderParam`, `AppendLevelParam` and `NormalizeTranscodingLevel`, 6.85 to 8.03; the shape of
`GetHwDeviceAndDecoderArgs`, R4-06); the void tail on 2026-10-19 (the Amd vaapi branch of
`EncodingHelper.VaapiFilters`, R4-05). Adopted by the campaign owner, the void tail under the
owner's mandate. Made a recipe of its own on 2026-12-11, text unchanged (Claude Code, Claude Opus
5.5).

---
## Recipe PO - Parameter Object for a Private Method

**Use when:** CodeScene reports *Excess Number of Function Arguments* on a `private` method (or on a
`public` method outside the plugin packages, under the conditions below); or the file reports
*Primitive Obsession* or *String Heavy Function Arguments* (see *For Primitive Obsession and String
Heavy Function Arguments* below).

**Not covered by:** Recipe CX, which creates a new method taking a context struct and leaves existing
signatures alone; Recipe D, which merges code, not parameters.

**How:**

1. Choose a contiguous run of the method's parameters, kept in their order.
2. It becomes one `private readonly record struct` nested at the end of the file that holds the
   method.
3. Every call site passes `new FooParts(...)` in place of that run, with the same argument
   expressions in the same order, so each argument is still evaluated once, left to right. Each
   construction is written on one line.
4. Inside the method each parameter `x` of the run is replaced by `parts.X` (the same name with an
   upper-case first letter), and nothing else changes.
5. A parameter of the run that the method assigns is first copied into a local of the same name, as
   the first statement of the method (`var a = parts.A;`), and the body keeps using `a`.
6. Two or more private methods of the class whose runs have the same names, types and order may
   share one struct. Where a method that received the struct passes the same run, unchanged, to
   another method that takes the same struct, it may pass the struct itself (`parts`) instead of
   building a new one: a `readonly record struct` is copied by value, so the callee sees the same
   values.
   Overloads of one name whose runs differ only in the type of one parameter (a name and a value:
   `(string name, int? value)`, `(string name, bool value)`) share one **generic** struct
   (`NamedValue<T>(string Name, T Value)`); each overload takes the instance of its own type
   argument, and each call site writes `new NamedValue<T>(...)` with the `T` of the overload the
   original call bound to, so no call can bind to another overload.
7. The method keeps its name, return type and accessibility.

**Only when:**

- the method is `private` (not `public`, `protected` or `internal`: those may be called by plugins
  or tests), not `virtual`, `override`, `abstract` or part of an interface, and is never used as a
  method group, a delegate or by name (`nameof`); other methods of the class may share its name
  (overloads), because after the change only the call sites that build the new struct can bind to
  it, but the build must pass with no new warning;
- every call site is in the same class, uses positional arguments for the run, and passes no named
  argument inside it;
- no parameter of the run is `ref`, `out`, `in` or `params` or has a default value;
- a method may have at most two runs, each contiguous and in order, each with its own struct;
- the struct has at most twelve members, the method ends with at most four parameters, and each
  construction is written on one line.

**A public method outside the plugin packages.** Public and protected signatures stay frozen; this
recipe never applies to them, with one exception: a `public` method of a class in an assembly that is
**not published as a plugin package** (`Jellyfin.Api`, `Emby.Server.Implementations`; the packages
are `Jellyfin.Controller`, `Jellyfin.Model`, `Jellyfin.Common`, `Jellyfin.Data` and `Jellyfin.Naming`,
see `<PackageId>` in the project files), when the method implements no interface or base member from
a package, is not a controller action (its parameters are the HTTP API), and no file under `tests/`
calls it (`git grep -n "Name(" -- tests` finds nothing). Then the conditions above apply as for a
private method, with "every call site is in the same class" replaced by "every call site is in the
solution", and the struct is `public readonly record struct`, nested in the method's class. Plugins
compile against the packages only, so they cannot see the change. A public nested type trips CA1034
(an error in `Jellyfin.Api`, a warning elsewhere): wrap the struct in `#pragma warning disable CA1034
// Parameter object of <Method>; nested to keep it with its only user` / `#pragma warning restore
CA1034`, as the codebase already does (`SubtitleEncoder.cs`, `SplitStringExtensions.cs`,
`OmdbProvider.cs`), and give it the XML documentation the project requires (`<summary>` and one
`<param>` per member where CS1591 or SA1600 is active).

**An `internal` method of such an assembly** (an extension method that only the controllers of
`Jellyfin.Api` call, say) is treated like the public method above: it implements no interface or base
member, no file under `tests/` calls it (`git grep -n "Name(" -- tests` finds nothing, also not through
`InternalsVisibleTo`), and every call site in the solution passes the new struct. The struct is `internal
readonly record struct`, nested in the method's class (CA1034 applies to externally visible types only, so
no pragma), with the XML documentation the project requires. Only `internal`, never `protected internal`.
*Added 2026-12-20: see the changes table.*

**For Primitive Obsession and String Heavy Function Arguments.** When the file reports either smell,
this recipe also applies to a private method with four or fewer parameters, for a run of two or more
parameters of which at least one is a primitive (`bool`, `string`, a number, or one of these nullable
or as an array): every other condition above holds. CodeScene flags *Primitive Obsession* when a file
has more than ten primitive arguments and they are more than 30 % of all its function arguments
(measured 2026-10-21: 26 of 89 passes, 27 of 89 is flagged; `Guid` counts as primitive; enums,
classes and structs do not, and the members of a `readonly record struct` are not counted as function
arguments; constructors appear not to be counted); *String Heavy Function Arguments* works the same
way for strings, so one such step is usually `FLAT` and the smell clears only after several. These
steps may be applied as **one group in one commit**, measured together; keep the group when it scores
`UP`, and stop adding methods as soon as the smell clears. Prefer runs whose values belong together (a
codec and its bit depth, a width and a height) and name the struct after what they describe
(`VideoSize`, not `FooParts`), and prefer methods whose run is passed through from a caller that
already has the struct. The struct parameter may be named after the struct (`size.Width`) instead of
`parts`. A value used inside an interpolated string stays a plain parameter (the guard counts the
interpolated string as one literal), as in Recipe CX. A group may change the call sites of its methods
in other files of the same class. The file then sits just under the threshold: a later step that adds
a primitive parameter can bring the smell back, so measure every later step.

**Before** (`HlsCodecStringHelpers.Vp9`, `GetVp9String`, a public method outside the packages):

```csharp
public static string GetVp9String(int width, int height, string pixelFormat, float framerate, int bitDepth)
{
    // ...
    var lumaPictureSize = width * height;
```

**After:**

```csharp
public static string GetVp9String(VideoSize size, string pixelFormat, float framerate, int bitDepth)
{
    // ...
    var lumaPictureSize = size.Width * size.Height;

#pragma warning disable CA1034 // Parameter object of GetVp9String; nested to keep it with its only user
    /// <summary>
    /// The width and height of a video.
    /// </summary>
    /// <param name="Width">Video width.</param>
    /// <param name="Height">Video height.</param>
    public readonly record struct VideoSize(int Width, int Height);
#pragma warning restore CA1034

// at the call site, in DynamicHlsHelper:
return HlsCodecStringHelpers.GetVp9String(
    new HlsCodecStringHelpers.VideoSize(width, height),
    state.VideoStream.PixelFormat,
    // ...
```

**Careful:** the finding is scored per file, so a single step is often `FLAT`; see the group rule
above.

**Evidence:** build, tests, guard. Adopted after compiling under warnings as errors and comparing
with the original on 20,000 random inputs, including a trace of the order in which call-site
arguments are evaluated, two runs, an assigned parameter and overloads of the same name.

**Provenance:** 2026-10-21, as rule 14 of Recipe E (31 of the 61 scope files below 10.00 carried
*Excess Number of Function Arguments*); overloads, assigned parameters and two runs the same day
(`UserViewManager.GetUserView`, `StreamBuilder.VideoStream.BuildStreamVideoItem`); shared and
forwarded structs the same day (`DynamicHlsHelper`, `StreamInfo`); the Primitive Obsession and
String Heavy Function Arguments clause the same day, with the threshold measured on 20 scratch
files; public methods outside the plugin packages on 2026-10-22 (`HlsCodecStringHelpers.Vp9`,
`StreamingHelpers`, `FileStreamResponseHelpers`, `LiveStreamHelper`), with the CA1034 pragma the
same day. Made under the campaign owner's mandate. Made a recipe of its own on 2026-12-11, text
unchanged (Claude Code, Claude Opus 5.5).

---
## Recipe XR - Extract Block Returning a Result Struct

**Use when:** CodeScene reports *Bumpy Road Ahead*, *Complex Method* or *Deep, Nested Complexity*,
and the block that would fix it writes two or three locals that are read after it, so Recipe E
step 4 skips it.

**Not covered by:** Recipe E, which returns a single value and invents no `out` parameters or
tuples; Recipe CI, for a block that writes no local read after it; Recipe EH, whose block leaves the
method.

**How:**

1. Declare one `private readonly record struct` (`FooResult`) holding the locals the block writes.
2. The block moves to a method that takes its inputs (plain parameters, or a Recipe CX context) and
   the current values of the locals it writes, as one `FooResult`.
3. The method's first statements copy them into locals of the same names
   (`var percent = current.Percent;`), the block follows unchanged, and the method returns
   `new FooResult(percent, position)`.
4. The call site is `var result = Foo(..., new FooResult(percent, position));` followed by one
   assignment per local (`percent = result.Percent;`), in the struct's order.
5. Every other local the block writes must be declared inside it and not read after it, with one
   exception: a local declared inside the block, assigned on every path through it and read after it
   (the bitmap a `switch` picks) may be a member too, as in step 7, in a block with no `continue` or
   `break` as well. The current value passed in for it is `default` (`null`), never read; the call site
   declares it from the result (`var currentImage = next.Image;`) after the assignments of the others.
   **Locals declared inside the block need no current value.** When the block is `T a; U b; <if or switch
   that assigns both on every path>` (the declarations directly before it move with it), the method
   takes only the block's inputs, declares `a` and `b` itself, and returns `new FooResult(a, b)`; the call
   site is `var result = Foo(...); var a = result.A; var b = result.B;`, with the declarations gone from the
   call site. Only when each of them is assigned on every path of the block (the compiler's definite
   assignment says so), and the block has no `continue`, `break` or `return`.
6. **In a loop, the whole body.** When the block is the **whole body** of the loop, each `continue;`
   becomes `return new FooResult(...current values...);`, the end of the body returns the same, and
   the call site is the assignment of each local from the result, with nothing after it in the body.
7. **In a loop, a `Skipped` flag.** Otherwise the struct gets one more member, `bool Skipped` (so at
   most two written locals plus `Skipped`, three members in all): each `continue;` becomes
   `return new FooResult(...current values..., true);`, the end of the block returns
   `new FooResult(..., false)`, and the call site assigns each local from the result and then runs
   `if (result.Skipped) { continue; }`. In this form a local declared inside the block and read after
   it (only on the paths where the block does not continue) may also be a member: the block assigns
   it on every path that falls through, each `continue;` returns `default` for it, and the call site
   declares it from the result (`var closer = result.Closer;`) before the
   `if (result.Skipped) { continue; }`. The `default` is never read, because the loop continues on
   those paths. The current value passed in for it is `default`.
8. **`break` (a `Stopped` flag):** the same two forms with `break` instead of `continue`: the member
   is `bool Stopped`, each `break;` that targets the enclosing loop becomes
   `return new FooResult(...current values..., true);`, and the call site assigns each local from the
   result and then runs `if (result.Stopped) { break; }`. A block may not contain both `break` and
   `continue`. The current values passed in carry `false` for `Stopped`.

**Only when:**

- the block contains no `return`, `break`, `continue`, `goto`, `yield` or `await`, except the
  `continue` of steps 6 and 7 and the `break` of step 8 (each only when it targets the enclosing
  loop);
- each written local is definitely assigned before the block, and none is captured by a lambda or
  local function anywhere in the method, or passed as `ref` or `out`;
- the struct has at most three members, the method at most four parameters, and each construction
  is on one line.

**Before** (`LibraryManager`, `GetCollectionFolders`, the `Stopped` form):

```csharp
while (item is not null)
{
    var parent = item.GetParent();

    if (parent is AggregateFolder)
    {
        break;
    }

    if (parent is null)
    {
        var owner = item.GetOwner();

        if (owner is null)
        {
            break;
        }

        item = owner;
    }
    else
    {
        item = parent;
    }
}
```

**After:**

```csharp
while (item is not null)
{
    var result = StepTowardCollectionRoot(new CollectionRootStep(item, false));
    item = result.Item;
    if (result.Stopped)
    {
        break;
    }
}

private static CollectionRootStep StepTowardCollectionRoot(CollectionRootStep current)
{
    var item = current.Item;
    var parent = item.GetParent();

    if (parent is AggregateFolder)
    {
        return new CollectionRootStep(item, true);
    }

    // ... unchanged, each break becoming return new CollectionRootStep(item, true) ...

    return new CollectionRootStep(item, false);
}

private readonly record struct CollectionRootStep(BaseItem Item, bool Stopped);
```

**Careful:** this is the one exception to Recipe E's "no result class": the result is returned by
value, so the caller sees nothing half-done.

**Evidence:** build, tests, guard. Each form was adopted after compiling under warnings as errors
and comparing with the original on 20,000 random inputs.

**Provenance:** 2026-10-21, as rule 15 of Recipe E (`JobLogger.ParseLogLine`, 10.00 in this form,
9.68 DOWN with plain parameters; `UserDataManager.UpdatePlayState`;
`PathExtensions.AttributeValueSearch`); the loop forms the same day
(`ProbeResultNormalizer.Itunes.ReadFromDictNode`, `PathExtensions.AttributeValueSearch`), with a
local declared inside the block as a member (`attributeCloser`), and the `Stopped` flag
(`LibraryManager.GetCollectionFolders`). Made under the campaign owner's mandate. Made a recipe of
its own on 2026-12-11, text unchanged (Claude Code, Claude Opus 5.5).

---
## Recipe EH - Extract an Exit Helper

**Use when:** CodeScene reports *Bumpy Road Ahead* or *Deep, Nested Complexity*, and the block that
would fix it (an `if`, an `if` / `else if` chain, or a nested block) has every path ending either in
a `return` or by falling through to the statement after it.

**Not covered by:** Recipe E, which cannot move a `return` that leaves the method; Recipe ET, whose
every path returns; Recipe CI, whose paths `continue`; Recipe XR, for a block that assigns locals read
after it.

**How:**

1. Move the block to a new method; the call site decides whether to return. Choose the form by the
   block's returns.
2. **Void method, `return;`:** the helper returns `bool`; each `return;` becomes `return true;`, the
   end of the helper is `return false;`, and the call site is `if (Helper(...)) { return; }`.
3. **One constant:** every `return` in the block returns the same constant (`null`, a literal or a
   `const`): as above, and the call site is `if (Helper(...)) { return <constant>; }`.
   The same holds when every `return` returns the same expression `e` that only builds a result from
   values the call site has (`NotFound()`, `new ContentResult()`, `Unauthorized("...")`): the call site
   is `if (Helper(...)) { return e; }`. `e` is evaluated once, at the point where the `return` stood
   (right after the helper's last statement), and uses no local declared inside the block.
4. **Any expressions, as the last statement of a loop body:** here a `continue;` that targets the
   enclosing loop counts as falling through. The helper returns a
   `private readonly record struct FooExit(bool Returned, T Value)`, where `T` is the method's return
   type; each `return e;` becomes `return new FooExit(true, e);`, each `continue;` and the end become
   `return new FooExit(false, default);`, and the call site is
   `var exit = Foo(...); if (exit.Returned) { return exit.Value; }`, with nothing after it in the body.
5. A `return` inside the block keeps its expression exactly; only where it ends up changes. The
   block's statements otherwise move unchanged.
6. The declarations directly before the block whose locals only the block reads may move with it, in
   their order (as in Recipe E step 8), so that they still run at the same point.
7. The `if` inside an `else` branch (`else { if (c) { ... } }`, or the inner block of an `else if`
   branch) is a block of its own: replacing it gives `else if (Helper(...)) { return; }`.
8. **Null-sentinel form, anywhere in the method.** When every `return e;` of the block returns a freshly
   constructed object that cannot be null (`new T()`, or a call of a non-virtual method whose every `return` is a freshly
   constructed object; an overridable callee could return null), the helper returns that object, and `null` at its end; the call site is
   `var found = Helper(...); if (found is not null) { return found; }` (or `return` of a value built from
   `found`, as the original block's `return` did). Only when the method's return type is a reference type.
   **Value-type form.** When the method returns `T?` for a value type `T` (`Guid?`) and every `return e;` of
   the block returns a value of type `T` (never `null` and never a `T?` that may be empty), the helper returns
   `T?`, each `return e;` stays and its end is `return null;`, and the call site is
   `var found = Helper(...); if (found.HasValue) { return found; }`. The original returned `e` converted to
   `T?`, which has the same value as `found`. The block's condition stays inside the helper (a
   `[NotNullWhen(true)]` guard on one of its parameters is then still seen by the compiler).

**Only when:** the block contains no `break`, `goto`, `yield` or `await`, no `continue` other than in
the third form, and assigns no local that is read after it (then Recipe XR or nothing applies); the
helper takes at most four parameters (or a Recipe CX context).

**Before** (`LibraryManager`, `RegisterItem`, the inner block of an `else if` branch):

```csharp
else if (!item.IsFolder)
{
    if (item is not Video && item is not LiveTvChannel)
    {
        return;
    }
}

_cache.AddOrUpdate(item.Id, item);
```

**After:**

```csharp
else if (IsUnsupportedNonFolder(item))
{
    return;
}

_cache.AddOrUpdate(item.Id, item);

private static bool IsUnsupportedNonFolder(BaseItem item)
{
    if (!item.IsFolder)
    {
        if (item is not Video && item is not LiveTvChannel)
        {
            return true;
        }
    }

    return false;
}
```

**Careful:** the block's own nesting moves with it, so this recipe removes a bump or a nesting level
only where the block sits inside a loop or a deeper `if`; on a block at the top of a void method it
is often `FLAT` (R6-15 `RegisterItem`). Measure it before relying on it. Step 7 is what removed both
bumps of `RegisterItem`.

**Evidence:** build, tests, guard. Each form was adopted after compiling under warnings as errors
and comparing with the original on 20,000 random inputs, with side effects inside the block and a
returned `null` in the third form.

**Provenance:** 2026-10-21, as rule 16 of Recipe E, reported as the blocker by all three agents of
the second Opus batch (`LibraryManager.RegisterItem`, `EncodingHelper.HwDecoders.GetHwaccelType`,
`StreamBuilder.Subtitles.GetExternalSubtitleProfile`); moving declarations and the note on `FLAT`
top-level blocks the same day; the inner `if` of an `else` branch on 2026-10-21
(`LibraryManager.RegisterItem`, 8.81 to 9.38 in three steps). Made under the campaign owner's
mandate. Made a recipe of its own on 2026-12-11, text unchanged (Claude Code, Claude Opus 5.5).

---
## Recipe OR - Replace Stacked Case Labels by an `or` Pattern

**Use when:** CodeScene reports *Complex Method* on a method whose `switch` holds a section of
several stacked `case` labels that do nothing (they only `break;` or return one constant), so the
labels set a floor no split can lower; or a `switch` expression holds adjacent arms with identical
results.

**Not covered by:** Recipe SS, which moves labels that do work into a helper but keeps their count;
Recipe P, which names an existing boolean expression and cannot remove a `case` label.

**How:**

1. Remove the section from the switch.
2. Before the switch the method gets `if (IsFoo(x)) { return c; }`, where `x` is the switch
   expression (a local, a parameter or a member access with no side effects) and `c` is the constant
   the section produced (the constant it returned, or the `return c;` after the switch its `break;`
   reached).
3. `IsFoo` is a new `private static bool` that returns `x is A or B or ...` with the labels in their
   original order. A comment in the section moves to the predicate.
4. When every section left in the switch returns, the trailing `return c;` after it becomes
   unreachable (CS0162) and is left out, as in Recipe SS.
5. **In a switch expression**, adjacent arms whose patterns are constants (no `when`) and whose
   result expressions are identical become one arm `A or B => r`, in their original order (run the
   guard with `--dedup`).

**Only when:** the section's labels are constants (enum members, literals); its body only leaves the
switch with `break;` (the switch then being followed by `return c;` with a constant `c`), or only
returns one constant `c`; no label is `default`, none has a `when` clause or a pattern other than a
constant, and the switch statement keeps at least one section.

**Before** (`StreamBuilder.TranscodingCases`, `IsUnsupportedPropertyCaseSkipped`):

```csharp
switch (context.Condition.Property)
{
    case ProfileConditionValue.AudioProfile:
    case ProfileConditionValue.Has64BitOffsets:
    // ... six more labels ...
        {
            // Not supported yet
            break;
        }

    case ProfileConditionValue.RefFrames:
        return IsRefFramesCaseSkipped(context);
    // ...
}

return false;
```

**After:**

```csharp
if (IsNotSupportedYetProperty(context.Condition.Property))
{
    return false;
}

switch (context.Condition.Property)
{
    case ProfileConditionValue.RefFrames:
        return IsRefFramesCaseSkipped(context);
    // ...
}

private static bool IsNotSupportedYetProperty(ProfileConditionValue property)
{
    // Not supported yet
    return property is ProfileConditionValue.AudioProfile
        or ProfileConditionValue.Has64BitOffsets
        // ...
        or ProfileConditionValue.VideoTimestamp;
}
```

**Careful:** CodeScene does not count `or` pattern alternatives toward cyclomatic complexity (it
counts `||`), so this lowers it by the number of labels. Measured through the MCP server: an `is`
pattern with nine `or` alternatives adds nothing, while ten `||` terms give cc 10.

**Evidence:** build, tests, guard (`--dedup` for the switch-expression form). Adopted after
compiling under warnings as errors and comparing with the original on 20,000 random inputs.

**Provenance:** 2026-10-21, as rule 17 of Recipe E
(`StreamBuilder.TranscodingCases.IsUnsupportedPropertyCaseSkipped`, cc 11, eight "not supported yet"
labels); the unreachable `return c;` and the switch-expression arm merge the same day
(`HlsCodecStringHelpers.Vp9.GetVp9ExtendedProfileString`, 9.38 to 9.68). Made under the campaign
owner's mandate. Made a recipe of its own on 2026-12-11, text unchanged (Claude Code, Claude Opus
5.5).

---
## Recipe XF - Extract Block Returning a Result Struct With an Exit Flag

**Use when:** CodeScene reports *Bumpy Road Ahead* or *Complex Method*, and the block that would fix
it (an `if` whose body branches again) writes locals that are read after it **and** ends some paths
in a `return` that leaves the method, so Recipe XR (no `return`) and Recipe EH (no locals read after
the block) each refuse it.

**Not covered by:** Recipe XR, whose block contains no `return` (its `Skipped` and `Stopped` flags are
for loops); Recipe EH, which refuses a block that assigns a local read after it; Recipe E, which
returns one value and moves no `return` out of the method.

**How:**

1. Declare one `private readonly record struct` (`FooResult`) with the locals the block writes (at
   most two) and `bool Skipped`.
2. The block moves to a new method that takes the values it reads (at most four parameters, or a
   Recipe CX context). The new method is `async Task<FooResult>` when the block contains `await`
   (Recipe E step 5: every `.ConfigureAwait(false)` stays). A local the block only writes is declared
   inside the new method; each of its declarations moves with the block.
3. Each `return e;` of the block that leaves the original method must return one constant (or
   nothing) on every such path: it becomes `return new FooResult(...the locals as they stand..., true);`.
   The end of the block is `return new FooResult(...the locals..., false);`.
4. The call site is the original `if` with the block replaced by
   `var result = Foo(...);` (awaited if async), then `if (result.Skipped) { return <that constant>; }`,
   then the locals assigned from the result. When the locals are declared before the `if` with their
   initial values, the struct itself may be declared there and replaced by the result
   (`var probed = new FooResult(null, null, false);` ... `probed = Foo(...);`), and the later code
   reads its members.
5. A block that is itself a chain of `if` / `else if` / `else` may be split further the same way: one
   helper per branch, and the chain's helper returns each branch's result.
6. A statement of the block that must run after it on the fall-through path only (a
   `ThrowIfCancellationRequested()` after the chain) stays at the call site, after the `Skipped`
   check, in its original position.
7. **Value form.** When the paths that leave the original method return different expressions (a
   freshly built object, say), the struct gets a member `Value` of the method's return type and the flag is
   named `Returned`: each `return e;` becomes `return new FooResult(...the locals..., e, true);`, the end
   returns `new FooResult(..., null or default, false)`, and the call site is
   `var scan = Foo(...); if (scan.Returned) { return scan.Value; }` followed by the locals assigned from the
   result. The struct has at most four members (two locals, `Value`, `Returned`). The locals the block only
   writes may be passed in with their initial values and returned, as in step 4.
8. A loop that stands wholly inside the block keeps its own `break` and `continue`.

**Only when:** every path that leaves the original method returns the same constant (or the method
is void), or the value form of step 7 applies; the block contains no `break`, `continue`, `goto` or `yield`
that leaves the block (a loop inside it may use its own); each written local is
definitely assigned before the block, and none is captured by a lambda or local function, or passed
as `ref` or `out`; the struct has at most three members (four in the value form of step 7: the two
written values, `Value` and `Returned`); `Value` is `null` or `default` on the fall-through path only when
the method's return type admits it.

**Before** (`FFProbeVideoInfo.ProbeVideo`, two locals assigned in a chain of two branches, each with an
early `return ItemUpdateType.MetadataImport;`):

```csharp
BlurayDiscInfo? blurayDiscInfo = null;
Model.MediaInfo.MediaInfo? mediaInfoResult = null;

if (!item.IsShortcut || options.EnableRemoteContentProbe)
{
    if (item.VideoType == VideoType.Dvd)
    {
        var vobs = _mediaEncoder.GetPrimaryPlaylistVobFiles(item.Path, null);
        if (vobs.Count == 0)
        {
            _logger.LogError("No playable .vob files found in DVD structure, skipping FFprobe.");
            return ItemUpdateType.MetadataImport;
        }

        mediaInfoResult = await GetMediaInfo(new Video { Path = vobs[0] }, cancellationToken).ConfigureAwait(false);
        await AddRemainingVobRuntimesAsync(vobs, mediaInfoResult, cancellationToken).ConfigureAwait(false);
    }
    else if (item.VideoType == VideoType.BluRay) { ... }
    else { mediaInfoResult = await GetMediaInfo(item, cancellationToken).ConfigureAwait(false); }

    cancellationToken.ThrowIfCancellationRequested();
}

await Fetch(item, cancellationToken, mediaInfoResult, blurayDiscInfo, options).ConfigureAwait(false);
```

**After:**

```csharp
var probed = new ProbedSource(null, null, false);

if (!item.IsShortcut || options.EnableRemoteContentProbe)
{
    probed = await ProbeSourceAsync(item, cancellationToken).ConfigureAwait(false);

    if (probed.Skipped)
    {
        return ItemUpdateType.MetadataImport;
    }

    cancellationToken.ThrowIfCancellationRequested();
}

await Fetch(item, cancellationToken, probed.MediaInfo, probed.BlurayDiscInfo, options).ConfigureAwait(false);

private async Task<ProbedSource> ProbeDvdAsync(Video item, CancellationToken cancellationToken)
{
    var vobs = _mediaEncoder.GetPrimaryPlaylistVobFiles(item.Path, null);
    if (vobs.Count == 0)
    {
        _logger.LogError("No playable .vob files found in DVD structure, skipping FFprobe.");
        return new ProbedSource(null, null, true);
    }

    var mediaInfoResult = await GetMediaInfo(new Video { Path = vobs[0] }, cancellationToken).ConfigureAwait(false);
    await AddRemainingVobRuntimesAsync(vobs, mediaInfoResult, cancellationToken).ConfigureAwait(false);
    return new ProbedSource(mediaInfoResult, null, false);
}

private readonly record struct ProbedSource(Model.MediaInfo.MediaInfo? MediaInfo, BlurayDiscInfo? BlurayDiscInfo, bool Skipped);
```

**Careful:** a skipped path returns the locals as they stood when it left (the Blu-ray helper returns
the `BlurayDiscInfo` it had read), although the caller does not read them. Side effects (logging,
reads) stay in the helper in their order. The struct is by value, so the caller sees nothing
half-done.

**Evidence:** build, tests, guard. Compiled under warnings as errors (a model of the DVD, Blu-ray and
plain branches, with `await`, `ConfigureAwait`, a logged side effect at each call and an exception thrown
at a random call) and compared with the original on 30,000 random inputs: 0 failures. Measured on
`FFProbeVideoInfo.ProbeVideo` (9.24 to 9.38, the Bumpy Road gone).

**Provenance:** 2026-12-18, `FFProbeVideoInfo.ProbeVideo` (R7-026): E, EH, XR, XL and P with
`[NotNullWhen(false)]` each measured FLAT or not applicable; the combination had no recipe. Added by a
task agent (Claude Code, Claude Sonnet 5.5).

---
## Recipe OL - Merge Stacked Case Labels That Share a Body into One `or` Pattern

**Use when:** CodeScene reports *Complex Method* on a method whose `switch` statement holds sections
with several stacked `case` labels that share one body that does work (`name = ...; break;`), so every
label counts toward the cyclomatic complexity and no extraction lowers it.

**Not covered by:** Recipe OR, whose labels do nothing (only `break;` or one returned constant) and
which moves them into a predicate before the switch; Recipe SS, which moves whole sections to a helper
but keeps the label count; Recipe P, which names a boolean expression and cannot rewrite a label.

**How:**

1. For each section of the switch whose labels are stacked (`case "a":` directly followed by
   `case "b":`, and so on, with nothing between them but whitespace), write the labels as one label
   `case "a" or "b":`, in their original order.
2. The body of the section, and the order of the sections, stay exactly as they were.
3. One commit may rewrite every such section of one method (and of several methods of one file).

**Only when:** every label of the section is a constant (a string, a character, a number or an enum
member), none is `default`, none has a `when` clause or a pattern other than a constant, and the
section has no comment between its labels (a comment moves above the merged label). A section whose
labels are not stacked is left as it is.

**Before** (`XmlReaderExtensions`, `GetPersonFromXmlNode`):

```csharp
case "name":
case "Name":
    name = subtree.ReadNormalizedString();
    break;
// ...
case "order":
case "sortorder":
case "SortOrder":
    sortOrder = ReadSortOrder(subtree, sortOrder);
    break;
```

**After:**

```csharp
case "name" or "Name":
    name = subtree.ReadNormalizedString();
    break;
// ...
case "order" or "sortorder" or "SortOrder":
    sortOrder = ReadSortOrder(subtree, sortOrder);
    break;
```

**Careful:** CodeScene does not count `or` pattern alternatives toward cyclomatic complexity (see Recipe
OR), so the method's number falls by the number of merged labels. For constant labels the compiler
matches `case a or b:` exactly when it matched `case a:` or `case b:`, in the same order of sections,
so the first matching section is the same; a label listed twice in one switch is a compile error before
and after.

**Evidence:** compiled under warnings as errors and compared with the original on 30,000 random inputs
(four switches over strings, enum members including undefined values, integers and characters, with
`break`, `return` and side effects in the bodies; 120,000 comparisons of result, `ref` value and an
order-of-effects log): 0 failures. Measured on `XmlReaderExtensions.GetPersonFromXmlNode`: cc 17 to 12,
8.94 to 9.07.

**Provenance:** 2026-12-20, `XmlReaderExtensions.GetPersonFromXmlNode` (four sections with stacked labels
that do work, so Recipe OR did not apply). A search of the server scope found 30 such sections in 19
files (`BaseItemXmlParser.Fields`, `EpisodeNfoParser`, `OpfReader`, `ProbeProvider`, `BaseNfoParser`,
`Photo` and others), so the shape recurs. Added by a task agent (Claude Code, Claude Sonnet 5.5).

---
## Recipe ETO - Extract a Returning Block That Assigns an `out` Parameter

**Use when:** CodeScene reports *Bumpy Road Ahead*, *Complex Method* or *Deep, Nested Complexity* on a
`Try...` method (a `bool` method with an `out` parameter), and the block that would fix it assigns the
method's `out` parameter on its paths and ends every path in `return`.

**Not covered by:** Recipe ET, which refuses a tail that assigns an `out` or `ref` parameter; Recipe E,
which returns one value, invents no `out` parameters and cannot move a `return` that leaves the method;
Recipe EH, whose block falls through on some paths; Recipe P, whose `out` variable is declared by the
expression itself.

**How:**

1. Take the block: the last statements of the method body (as in Recipe ET), or one `if` block in the
   middle of the method whose every path returns, with the `if` condition staying at the call site.
2. Move it to a new `private static` method (`private` when it uses instance members) that returns the
   same type as the original and has an `out` parameter with the **same name, type and attributes** as
   the original's (`[NotNullWhen(true)] out IPAddress[]? addresses`), placed after the original as in
   Recipe E step 2. Every statement of the block moves unchanged, in the same order, including each
   assignment of the `out` parameter and each `return`.
3. Pass in every variable the block reads (Recipe E step 3), as plain parameters, a Recipe CX context
   or a Recipe PO struct; at most four parameters besides the `out` parameter.
4. The block becomes `return Helper(..., out addresses);` (a tail), or the `if` body becomes
   `return Helper(..., out addresses);` (a mid block).
5. A call inside the block to the original method itself (a recursive call) stays as it was.

**Only when:** the block assigns no other `out` or `ref` parameter, contains no `yield`, and does not
read the `out` parameter before assigning it (the compiler already refuses that); every path of the
block returns or throws, so the helper's `out` parameter is assigned on every path that returns, as
the compiler demands; the block assigns no local that code after the call site (a `finally` or the
disposal of a `using` included) reads, because the helper receives locals by value.

**Before** (`NetworkUtils`, `TryParseHost`):

```csharp
    var hosts = new List<string>();
    // ... split the host, try a DNS lookup, try an IP address, assigning addresses on each path ...
    addresses = Array.Empty<IPAddress>();
    return false;
}
```

**After:**

```csharp
    return TryParseHostSegments(host, out addresses, isIPv4Enabled, isIPv6Enabled);
}

private static bool TryParseHostSegments(ReadOnlySpan<char> host, [NotNullWhen(true)] out IPAddress[]? addresses, bool isIPv4Enabled, bool isIPv6Enabled)
{
    var hosts = new List<string>();
    // ... unchanged ...
    addresses = Array.Empty<IPAddress>();
    return false;
}
```

**Careful:** an `out` argument is passed by reference, so the helper writes the caller's own variable:
the value the caller sees after the call, including after an exception thrown in the block, is the one
it saw before. Keep the `[NotNullWhen(...)]` attribute on the helper's parameter, or the caller's
nullable analysis fails (CS8762). Measure it: it moves cyclomatic complexity into the helper, so it
helps when the original is a *Complex Method* that the helper then splits, or when the file has room
for another method.

**Evidence:** compiled under warnings as errors and compared with the original on 30,000 random inputs,
two models (a tail with a `try` / `catch`, a DNS-like probe that throws at a random call, and a mid
block with a recursive call), each compared on the result, the `out` value (seeded with a sentinel),
the exception type and message, and an order-of-effects log: 60,000 comparisons, 0 failures. Measured
on `NetworkUtils.TryParseHost`: 9.48 to 9.53.

**Provenance:** 2026-12-20, `NetworkUtils.TryParseHost` (4 bumps, cc 13) and `TryParseToSubnet`
(`out IPData? result`, 2 bumps, cc 11): Recipes ET and EH were refused by the `out` parameter. Added by a
task agent (Claude Code, Claude Sonnet 5.5).

---
## Recipe LL - Lift a Lambda Body Into a Private Method

**Use when:** CodeScene reports *Bumpy Road Ahead*, *Complex Method* or *Deep, Nested Complexity* on a
method whose bumps stand inside one lambda with a block body (a `Select(i => { ... })` that returns on
every path), because CodeScene counts the lambda's branches toward the method that contains it.

**Not covered by:** Recipe ET, which moves the last statements of a method body, not the body of a
lambda in the middle of an expression; Recipe E, which moves statements that fall through and cannot
move a block that returns on every path from inside a lambda; Recipe P, which names a boolean
expression.

**How:**

1. Take a lambda with a block body whose every path ends in `return` (or `throw`) and that has a single
   parameter (`i => { ... }`).
2. Move the statements of the block, in the same order and unchanged, to a new `private static` method
   placed after the method that held the lambda, with the lambda's parameter as its first parameter.
3. A local of the enclosing method that the lambda reads (and does not assign) becomes one more
   parameter of the new method; an instance member it reads makes the new method non-`static`.
4. The return type of the new method is the lambda's inferred return type: when the lambda returns
   values of several derived types, the type that was inferred (the common base type, as the compiler
   reported it), never a different one.
5. The lambda becomes `i => Helper(i, ...)`, with the same parameter name; the arguments are the
   parameter and the captured locals.

**Only when:** the lambda assigns no local of the enclosing method and is not `async`; it contains no
`yield`; it has no `ref` or `out` capture; the new method has at most four parameters; the lambda has
exactly one parameter, captures no type parameter or local function of the enclosing method, and calls
no mutating method on a captured struct (the helper would act on a copy); the call it is passed to is
not an `IQueryable` or `Expression<...>` overload (refuse it; the lambda alone does not show which
overload binds); the helper's return type is the type the lambda returned (`?` where the lambda
returned `null` in a nullable-enabled file) and the downstream calls (`DistinctBy`, `Where`) keep
their inferred element type. The lambda is still
called exactly once per element and at the same time as before: a lazy `Select` stays lazy, because
only the body moved.

**Before** (`BaseDynamicImageProvider.GetStripCollageImagePaths`):

```csharp
return items
    .Select(i =>
    {
        // Use Backdrop instead of Primary image for Library images.
        if (useBackdrop)
        {
            var backdrop = i.GetImageInfo(ImageType.Backdrop, 0);
            if (backdrop is not null && backdrop.IsLocalFile)
            {
                return backdrop.Path;
            }
        }

        var image = i.GetImageInfo(ImageType.Primary, 0);
        // ... Thumb, then return null ...
    })
    .Where(i => !string.IsNullOrEmpty(i));
```

**After:**

```csharp
return items
    .Select(i => GetStripCollageImagePath(i, useBackdrop))
    .Where(i => !string.IsNullOrEmpty(i));

private static string GetStripCollageImagePath(BaseItem i, bool useBackdrop)
{
    // Use Backdrop instead of Primary image for Library images.
    if (useBackdrop)
    {
        var backdrop = i.GetImageInfo(ImageType.Backdrop, 0);
        // ... unchanged ...
    }

    // ... unchanged ...
    return null;
}
```

**Careful:** after the lift, the helper can still be a *Bumpy Road* or *Complex Method* of its own; the
step must score `UP`, and a further split of the helper is a Recipe ET or XL step. A lambda that
captures an instance member needs a non-`static` helper (`CA1822` is not raised then). Exceptions thrown
in the body surface from the same enumeration point as before.

**Evidence:** build, tests, guard. Compiled under warnings as errors and compared with the original
on 25,000 random inputs times three lambda shapes (a lambda that captures a local and returns `null` on
some paths with a log of every call made on the element; a lambda returning four derived types of one
base type, then `DistinctBy`; a lambda that throws at a random element, compared by exception type and
message at the enumeration point): 75,000 comparisons, 0 failures. Measured on
`BaseDynamicImageProvider.GetStripCollageImagePaths` (9.38 to 9.68) and
`DynamicImageProvider.GetItemsWithImages` (9.16 to 9.53).

**Provenance:** 2026-12-20, `BaseDynamicImageProvider.GetStripCollageImagePaths` and
`DynamicImageProvider.GetItemsWithImages` (Complex Method and Bumpy Road inside a `Select` lambda that
Recipes E and ET could not reach). Added by a task agent (Claude Code, Claude Sonnet 5.5).

---
## Recipe LB - Extract a Whole Loop Body That Continues on Some Paths

**Use when:** CodeScene reports *Bumpy Road Ahead*, *Deep, Nested Complexity* or *Complex Method* on a
method whose bumps stand in the body of a loop, and the body (the whole of it) ends some paths in
`continue` and falls out at its end on the others, and assigns no local that is read later.

**Not covered by:** Recipe E, which cannot move a `continue`; Recipe CI, which moves a block of the loop
body and leaves `if (Helper(...)) { continue; }` at the call site (when the block is the whole body that
`if` is a no-op that still counts as a branch); Recipe XR (step 6), for a whole body that writes locals
read later.

**How:**

1. Move the whole body of the loop to a new `private` method that returns nothing (`private static` when
   it uses no instance member), placed after the current method as in Recipe E step 2.
2. The loop variable and every local the body reads become parameters (at most four, or a Recipe CX
   context). The body's own locals stay declared inside.
3. Each `continue;` that targets this loop becomes `return;`. A `continue;` inside a loop of the body's
   own is untouched. The end of the body is the end of the method.
4. The loop body becomes the single call `Helper(...);`.
5. When the body contains `await`, the method is `async Task` and the call is awaited, with every
   `.ConfigureAwait(false)` kept (Recipe E step 5).
6. **A leading check stays in the loop.** When the body starts with one statement that only calls a
   method and uses no result (`cancellationToken.ThrowIfCancellationRequested();`), that statement
   stays as the first statement of the loop body and the rest of the body moves, so the loop is
   `<the statement> Helper(...);`. Steps 1 to 5 apply to the part that moves; the staying statement is
   not a parameter of the helper unless the moved part reads the same value. Only when the staying
   statement declares nothing and assigns no local, and nothing else precedes the moved part.

**Only when:** the body contains no `break` that targets the loop, no `return`, `yield` or `goto`, and
assigns no local declared outside the loop body (it may change objects it is passed, such as a list or a
dictionary, as Recipe E step 8 allows); a `foreach` loop variable is read only; a body that reads a `ref` struct, `Span` or `in`/`ref` local
cannot move into an `async` helper; the call-site `await` takes the `ConfigureAwait` value of the body's
awaits (`false` when all of them are `false`) and never introduces a `true` or default hop.

**Before** (`AudioResolver.ResolveMultipleAudio`, the loop body that Recipe CI moved with a call-site
`continue`; `MovieSimilarItemsProvider.ApplyDimensionScores`, a nested loop body):

```csharp
foreach (var key in sourceKeys)
{
    if (!keyToCandidates.TryGetValue(key, out var candidates))
    {
        continue;
    }

    foreach (var candidateId in candidates)
    {
        scoreMap[candidateId] = scoreMap.GetValueOrDefault(candidateId) + weight;
    }
}
```

**After:**

```csharp
foreach (var key in sourceKeys)
{
    AddCandidateScores(keyToCandidates, key, weight, scoreMap);
}

private static void AddCandidateScores<TKey>(Dictionary<TKey, List<Guid>> keyToCandidates, TKey key, int weight, Dictionary<Guid, int> scoreMap)
    where TKey : notnull
{
    if (!keyToCandidates.TryGetValue(key, out var candidates))
    {
        return;
    }

    foreach (var candidateId in candidates)
    {
        scoreMap[candidateId] = scoreMap.GetValueOrDefault(candidateId) + weight;
    }
}
```

**Careful:** a `continue` and a `return;` at the end of the body both end the iteration, and the loop
header (the condition, the increment, the enumerator) runs exactly as before. The helper is a bump of its
own only if the body still holds several nested blocks; the step must score `UP`. A body that is itself
only one `if` should use Recipe E.

**Evidence:** compiled under warnings as errors and compared with the original on 25,000 random inputs
times two models (a body with two `continue` paths, an inner loop with its own `continue`, and an
order-of-effects log; an `async` body with `ConfigureAwait(false)` and an exception thrown at a random
step, compared by exception type, message and log): 50,000 comparisons, 0 failures.

**Provenance:** 2026-12-20, `MovieSimilarItemsProvider.ApplyDimensionScores` and `ComputeBatchScoresAsync`
(loop bodies with `continue`, one with `await`), and `AudioResolver.ResolveMultipleAudio` (done first with
Recipe CI, leaving a redundant `if (...) { continue; }` as the last statement of the loop). Added by a task
agent (Claude Code, Claude Sonnet 5.5).
## Recipe PA - Replace Guarded Identical Actions by a Predicate

**Use when:** CodeScene reports *Bumpy Road Ahead* on a method whose `if` / `else if` chain (or
`switch`) holds branches that each contain one nested `if (c) { A }` with the same action `A`, so every
branch is a bump and Recipe XL would only move the chain.

**Not covered by:** Recipe XL, which moves the tail of a chain but keeps the nested `if`s (the bumps
move with it); Recipe P, which names a condition that already stands alone; Recipe EH, whose block
leaves the method with `return` instead of performing an action on the paths that match.

**How:**

1. The method (the `void` method that holds the chain, or the chain moved there by Recipe E) keeps its
   name and gets one new `private` method `bool IsFooMet(...)` that takes the values the chain's
   conditions read.
2. In `IsFooMet` each branch becomes `if (<outer condition>) { return <inner condition>; }`, in the
   chain's order, and the method ends with `return false;`.
3. The original method body becomes `if (IsFooMet(...)) { A }`.
4. A branch of the chain that does not have the shape `if (c) { A }` with the same `A` stays out
   of the chain as it is: the chain is cut at that branch (Recipe XL).

**Only when:** the chain is the whole body, or the last statements, of the method; every branch holds exactly one nested `if` with no `else` and nothing else, no condition contains `await` or `yield`, `A` uses no variable that a condition declares (pattern or `out var`), the `A` of all branches is
the same statement (same text, same arguments), the outer conditions are the chain's own (each is
evaluated at most once, in order, as before), the helper has at most four parameters (or a Recipe
CX context), and the original has no final `else`.

**Before** (`SyncPlayAccessHandler`, `HandleGroupRequirement`):

```csharp
if (requirement.RequiredAccess == SyncPlayAccessRequirementType.CreateGroup)
{
    if (user.SyncPlayAccess == SyncPlayUserAccessType.CreateAndJoinGroups)
    {
        context.Succeed(requirement);
    }
}
else if (requirement.RequiredAccess == SyncPlayAccessRequirementType.JoinGroup)
{
    if (CanJoinGroups(user))
    {
        context.Succeed(requirement);
    }
}
// ... one more branch
```

**After:**

```csharp
if (IsGroupRequirementMet(requirement, user, userId))
{
    context.Succeed(requirement);
}

private bool IsGroupRequirementMet(SyncPlayAccessRequirement requirement, User user, Guid userId)
{
    if (requirement.RequiredAccess == SyncPlayAccessRequirementType.CreateGroup)
    {
        return user.SyncPlayAccess == SyncPlayUserAccessType.CreateAndJoinGroups;
    }
    // ... the other branches, then
    return false;
}
```

**Careful:** when an outer condition is true and its inner condition is false the original does nothing
and does not look at later branches; the helper returns the inner condition's value, so it does not either.
Each condition is evaluated exactly as often as before. The action `A` now runs after the helper
returns, with no statement in between.

**Evidence:** compiled under warnings as errors and compared with the original on 20,000 random inputs
(three branches with non-exclusive outer conditions, an effect log of every condition evaluated and
every action): 0 failures. Measured on `SyncPlayAccessHandler.HandleGroupRequirement`: 9.84 to 10.00.

**Provenance:** 2026-12-20, `SyncPlayAccessHandler.HandleGroupRequirement` (Bumpy Road Ahead, three bumps,
which Recipes XL and EH did not reach). Added by a task agent (Claude Code, Claude Sonnet 5.5).

---
## Recipe LV - Extract a Whole Loop Body That Carries One Value

**Use when:** CodeScene reports *Bumpy Road Ahead*, *Deep, Nested Complexity* or *Complex Method* on a
method whose bumps stand in the body of a loop, and the body (the whole of it) ends some paths in
`continue`, and assigns exactly one local declared outside the loop (a value the iterations carry, such as
the pending header line of a list parser) that the next iteration or later code reads.

**Not covered by:** Recipe LB, whose body assigns no local read later (the helper returns nothing); Recipe XR
(step 6), a result struct for two or three locals, where one carried value needs no struct; Recipe CI, whose
block is not the whole body and writes no local read later; Recipe E, which cannot move a `continue`.

**How:**

1. Move the whole body of the loop to a new `private` method (`private static` when it uses no instance
   member) that returns the type of the carried local, placed after the current method as in Recipe E step 2.
2. The loop variable, the carried local and every other local the body reads become parameters (at most four,
   or a Recipe CX context for the values the body only reads). The body's own locals stay declared inside.
3. Each `continue;` that targets this loop becomes `return x;`, where `x` is the carried local (now a
   parameter of the helper, assigned in the body as before); a `continue;` that follows an assignment
   `x = v;` keeps the assignment and then returns `x`. A `continue;` inside a loop of the body's own is
   untouched. The end of the body is `return x;`.
4. The loop body becomes the single statement `x = Helper(...);`, with the carried local passed in as its
   own argument.
5. When the body contains `await`, the method is `async Task<T>` and the call is awaited, with every
   `.ConfigureAwait(false)` kept (Recipe E step 5); the call-site `x = await Helper(...)` ends in
   `.ConfigureAwait(false)` when all of the body's awaits do.

**Only when:** no `catch` or `finally` outside the loop reads `x` (if the body throws after assigning `x`,
the original leaves `x` updated and the helper would leave the caller's `x` at its old value); the body assigns no local declared outside the loop body other than `x` (it may change objects
it is passed, such as a list, as Recipe E step 8 allows); it contains no `break` that targets the loop, no
`return`, `yield` or `goto`; `x` is not captured by a lambda or local function and not passed as `ref` or
`out`; a `foreach` loop variable is read only; a body that reads a `ref` struct, `Span` or `in`/`ref` local
cannot move into an `async` helper; the call-site `await` never introduces a `true` or default
`ConfigureAwait` hop.

**Before** (`M3uParser.GetChannelsAsync`; `extInf` is the carried local):

```csharp
await foreach (var line in reader.ReadAllLinesAsync().ConfigureAwait(false))
{
    var trimmedLine = line.Trim();
    if (string.IsNullOrWhiteSpace(trimmedLine))
    {
        continue;
    }
    // ... a header line sets extInf; a URL line adds a channel, and sets extInf = string.Empty,
    // and for an invalid URL logs, sets extInf = string.Empty and continues
}
```

**After:**

```csharp
var listing = new ChannelListing(channelIdPrefix, tunerHostId);

await foreach (var line in reader.ReadAllLinesAsync().ConfigureAwait(false))
{
    extInf = ReadChannelLine(line, extInf, channels, listing);
}

private string ReadChannelLine(string line, string extInf, List<ChannelInfo> channels, ChannelListing listing)
{
    var trimmedLine = line.Trim();
    if (string.IsNullOrWhiteSpace(trimmedLine))
    {
        return extInf;
    }
    // ... unchanged; the invalid-URL path reads extInf = string.Empty; return extInf;
    return extInf;
}
```

**Careful:** a `continue` and a `return x;` at the end of the body both end the iteration with the same
value of `x` as the original left in the local, so the next iteration starts from it. The loop header runs
exactly as before. The helper is a bump of its own only if the body still holds several nested blocks; the
step must score `UP`.

**Evidence:** compiled under warnings as errors and compared with the original on 25,000 random inputs times
two models (a synchronous list parser with a carried header, three `continue` paths and a log of every effect;
an `async` body with `ConfigureAwait(false)`, a carried counter reset on one `continue` path and an exception
thrown at a random call, compared on result, effect log, call count and exception message): 50,000
comparisons, 0 failures.

**Provenance:** 2026-12-20, `M3uParser.GetChannelsAsync` (Bumpy Road with two bumps and cc 11: the loop body
carries `extInf` and continues on three paths, so Recipes LB, CI and XR refused it; 8.41 to 8.81 with the
helper). Added by a task agent (Claude Code, Claude Sonnet 5.5).

---
## Recipe EA - Extract an Exit Helper That Awaits

**Use when:** CodeScene reports *Bumpy Road Ahead*, *Complex Method* or *Deep, Nested Complexity* on an
`async` method, and the block that would fix it (an `if` or a nested block) either returns from the
method or falls through to the statement after it, and contains `await`.

**Not covered by:** Recipe EH, whose block contains no `await`; Recipe XF, for a block that also writes
locals read after it; Recipe E, which cannot move a `return` that leaves the method; Recipe ET, whose
every path returns.

**How:**

1. Move the block to a new `private` method, placed after the current one as in Recipe E step 2, that
   returns `Task<bool>` and is `async`. Every statement of the block moves unchanged, in the same order.
2. Each `return;` of the block becomes `return true;`; the end of the helper is `return false;`.
3. The call site is `if (await Helper(...).ConfigureAwait(false)) { return; }`, where the block stood.
4. Every `await` inside the block keeps its `.ConfigureAwait(false)`. The call-site `await` takes the
   `ConfigureAwait` value of the block's awaits (`false` when all of them are `false`) and never
   introduces a `true` or a default hop.
5. The values the block reads become parameters (at most four, or a Recipe CX context; a value that
   Recipe PO already put in a struct travels as that struct).
6. **One constant.** When every `return` of the block returns the same constant (`Task<T>` method:
   `return null;`), the helper is as in Recipe EH step 3 (`bool`, `return true;`) and the call site is
   `if (await Helper(...).ConfigureAwait(false)) { return <constant>; }`.
7. **Fresh object.** When every `return e;` of the block returns a freshly constructed object that cannot be
   null (`new T(...)`, never a call of an overridable method) and the method's return type is a reference
   type, the helper is `async Task<T?>` (the common type of the returned objects, or the method's return
   type): each `return e;` stays, the end of the helper is `return null;`, and the call site is
   `var found = await Helper(...).ConfigureAwait(false); if (found is not null) { return found; }`
   (`M3UTunerHost.GetChannelStream`, the stream-sharing block).

**Only when:** the method is `async` and returns `Task` (or `Task<T>` with step 6); the block assigns no
local that is read after it, contains no `break`, `continue` (other than in a loop of its own), `goto`,
`yield`, `ref` local or `await using` / `using` declaration whose scope ends after the block, and its
`return` statements are the ones of step 2 or 6; the helper takes at most four parameters. The block's awaits all use the same `ConfigureAwait` value (a mix is refused); the enclosing method has no
`ref` or `out` parameter that the block reads (an `async` helper cannot take one); the block assigns no local
that a `catch`, a `finally` or a lambda reads after it, and does not mutate a by-value struct parameter or a
local that the caller still reads; a local that moves into the helper has a side-effect-free initializer.
A block inside
a `try` whose `finally` or `catch` runs on the `return`: the call-site `return` runs them exactly as the
original `return` did, because the helper has already completed.

**Before** (`TrickplayManager.RefreshTrickplayDataInternal`, inside a `try` in a `using` of a lock):

```csharp
// Import existing trickplay tiles
if (!refresh.Replace && outputDir.Exists)
{
    var existingFiles = outputDir.GetFiles();
    if (existingFiles.Length > 0)
    {
        var hasTrickplayResolution = await HasTrickplayResolutionAsync(video.Id, actualWidth).ConfigureAwait(false);
        if (hasTrickplayResolution)
        {
            _logger.LogDebug("Found existing trickplay files for {ItemId}.", video.Id);
            return;
        }
        // ...
        return;
    }
}
```

**After:**

```csharp
if (await ImportExistingTrickplayAsync(video, refresh, actualWidth, outputDir).ConfigureAwait(false))
{
    return;
}

private async Task<bool> ImportExistingTrickplayAsync(Video video, TrickplayRefreshSettings refresh, int actualWidth, DirectoryInfo outputDir)
{
    // the block, each `return;` as `return true;`
    return false;
}
```

**Careful:** like Recipe EH, the block's own nesting moves with it, so the step removes bumps only where
the block holds more than the helper's call; measure it. An exception thrown inside the helper reaches
the caller's `catch` and `finally` as before.

**Evidence:** compiled under warnings as errors and compared with the original on 25,000 random inputs
(a block with a `return` on two paths and a fall-through, three awaits with `ConfigureAwait(false)`, an
exception thrown at a random await, a `try` / `finally` around the call): the effect log, the exception
message and the number of awaited steps were equal in all 25,000 runs, 0 failures.

**Provenance:** 2026-12-20, `TrickplayManager.RefreshTrickplayDataInternal` (8.40 to 8.46): Recipe EH
refuses a block with `await`, and the block does not write a local, so Recipe XF does not apply. Added by
a task agent (Claude Code, Claude Sonnet 5.5).

---
## Recipe DX - Deduplicate Copies Whose Differing Values Travel in a Struct

**Use when:** CodeScene reports *Bumpy Road Ahead*, *Complex Method* or *Large Method* on a method that
holds three or more copies of one block, each applied to another variable, with the copies differing in
the values they read (four or more, so Recipe D stays out) and in the variable they work on.

**Not covered by:** Recipe D, which allows at most three differing values and a helper of four
parameters; Recipe CX, which moves one block and constructs its struct once for blocks that read the
same values; Recipe PO, which changes the parameters of an existing method.

**How:**

1. Declare a `private readonly record struct` (`FooChange`), nested at the end of the class, with one
   member for each value that differs or is shared by the copies (the shared variables too), named after
   what the values are.
2. Move the block that all copies have in common to a new `private` method placed after the current one,
   taking the variable the copies work on (typed as the base type that declares every member the block
   uses) and the struct. In the helper the block is the copy character for character, except that the
   variable is replaced by the parameter's name and each differing or shared value by `change.X`.
3. Each copy becomes one statement, `Helper(variable, new FooChange(v1, v2, ...));`, with the values
   that copy used, written on one line and in the struct's order.
4. When the copies contain `await`, the helper is `async Task`, every `.ConfigureAwait(false)` stays, and
   the call is awaited with `.ConfigureAwait(false)` (as in Recipe LB).
5. Statements of a copy that precede or follow the common block stay at the call site, in their place.

**Only when:** the copies are identical character for character apart from the variable and the values;
every value is read from a local or a property of a local or of `request`, with no side effect and no
change between the construction and the point where the copy read it (a value the block itself assigns
is not read from the struct after that; the struct is a copy); the variable's members are the same
members on every type used (no `new` hiding, no overload that differs by type); the struct has at most
eight members; the helper has two parameters; the helper is `static` when it uses no instance member.

**Before** (`ItemUpdateController.UpdateItem`, four copies, here two of them):

```csharp
foreach (var ep in season.Children.OfType<Episode>())
{
    ep.SeasonName = season.Name;

    if (!ep.LockedFields.Contains(MetadataField.OfficialRating))
    {
        ep.OfficialRating = GetPropagatedRating(ep.OfficialRating, previousOfficialRating, request.OfficialRating);
    }

    ep.CustomRating = GetPropagatedRating(ep.CustomRating, previousCustomRating, request.CustomRating);
    // ... tags, OnMetadataChanged, UpdateToRepositoryAsync
}
// the same block again for a season (previousOfficialRating, request.OfficialRating, ...),
// for an episode of a series (previousSeasonOfficialRating, season.OfficialRating, ...)
// and for a track of an album
```

**After:**

```csharp
foreach (var ep in season.Children.OfType<Episode>())
{
    ep.SeasonName = season.Name;

    await UpdateRatingsAndTagsAsync(ep, new RatingTagChange(previousOfficialRating, request.OfficialRating, previousCustomRating, request.CustomRating, addedTags, removedTags)).ConfigureAwait(false);
}

private static async Task UpdateRatingsAndTagsAsync(BaseItem child, RatingTagChange change) { /* the common block */ }
private readonly record struct RatingTagChange(string? PreviousOfficialRating, string? NewOfficialRating, string? PreviousCustomRating, string? NewCustomRating, List<string> AddedTags, List<string> RemovedTags);
```

**Careful:** the guard runs with `--dedup`. The common block starts after the statements that differ
between copies (`ep.SeasonName = season.Name;`, `ep.SeriesName = rseries.Name;`); those stay where they
are. A value that changes between the copy's start and its use (the parent's rating, assigned before the
child loop) is read when the struct is built, inside the loop, as the copy read it.

**Evidence:** compiled under warnings as errors and compared with the original on 25,000 random trees
(null and mixed-case ratings, locked fields, tags, two nesting modes with the parent's values mutated before
the children are processed; final state and the effect log of every change and update): 0 failures.

**Provenance:** 2026-12-20, `ItemUpdateController.UpdateItem` (cc 47, four copies of the rating and tag
propagation; 6.53 to 7.24). Added by a task agent (Claude Code, Claude Sonnet 5.5).

---
## Recipe MN - Merge Nested Ifs

**Use when:** CodeScene reports *Bumpy Road Ahead* or *Deep, Nested Complexity*, and the nesting comes
from an `if` whose block holds nothing but another `if`: `if (A) { if (B) { S } }`.

**Not covered by:** Recipe G, which inverts a condition and returns early (no return is possible where
other statements follow); Recipe P, which names a condition without removing a nesting level; Recipe PA,
for branches that repeat the same action.

**How:**

1. Replace the two `if` statements by one, `if (A && B) { S }`, with `S` unchanged and the braces and
   indentation of a single `if`.
2. `A` and `B` are copied character for character. A top-level `||` (or `?:`, or an assignment) in one of
   them is parenthesised: `(A1 || A2) && B`, `A && (B1 || B2)`. Nothing else is parenthesised, and no
   term is reordered, so each term is evaluated in the same cases, in the same order, as before.
3. A pattern variable or an `out var` declared in `B` stays declared in the merged condition and is
   definitely assigned in `S`, as it was.
4. A comment between the two statements moves above the merged `if`.

**Only when:** neither `if` has an `else` branch, the outer block holds no statement besides the inner
`if` (nothing before or after it), and no variable declared in `A` shares its name with one in `B`.

**Before** (`ItemUpdateController.UpdateItem`, the private part that sets the artists):

```csharp
if (request.AlbumArtists is not null)
{
    if (item is IHasAlbumArtist hasAlbumArtists)
    {
        hasAlbumArtists.AlbumArtists = Array.ConvertAll(request.AlbumArtists, i => i.Name.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }
}
```

**After:**

```csharp
if (request.AlbumArtists is not null && item is IHasAlbumArtist hasAlbumArtists)
{
    hasAlbumArtists.AlbumArtists = Array.ConvertAll(request.AlbumArtists, i => i.Name.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
}
```

**Careful:** the merged condition counts as one conditional with `&&`; where `A` or `B` is already long,
the step can bring *Complex Conditional* (three or more operators in one expression); measure it, and
use Recipe P on the merged condition's terms if that smell appears.

**Evidence:** compiled under warnings as errors and compared with the original on 25,000 random inputs
(pattern variables, a logged evaluation of every term, `||` terms in both conditions, three shapes
per run; effect log and final state): 0 failures.

**Provenance:** 2026-12-20, `ItemUpdateController.UpdateItem`, the artist blocks (8.81 to 8.95). Added by
a task agent (Claude Code, Claude Sonnet 5.5).

---
## Recipe LA - Lift an Async Lambda Body Into a Private Method

**Use when:** CodeScene reports *Bumpy Road Ahead*, *Complex Method* or *Deep, Nested Complexity* on a
method whose branches stand inside one `async` lambda (a callback of `Parallel.ForEachAsync`, a
`Task.Run`, an event handler), which Recipe LL refuses (it is `async` and may have two parameters).

**Not covered by:** Recipe LL, whose lambda is not `async` and has one parameter and whose every path
returns a value; Recipe E, which cannot move a block that `return`s out of a lambda; Recipe LB, whose body
is the body of a loop.

**How:**

1. Take an `async` lambda with a block body (`async (item, cancellationToken) => { ... }`) whose paths end
   in `return;`, a throw or the end of the block (the lambda returns `Task` or `ValueTask`, no value).
2. Move the statements of the block, in the same order and unchanged, to a new `private async Task`
   method placed before or after the method that held the lambda, with the lambda's parameters first,
   in order, and then every local of the enclosing method the body reads and does not assign. An instance
   member it reads makes the method an instance method; otherwise it is `private static`.
3. The lambda keeps its signature and `async`, and its body becomes the single statement
   `await Helper(item, cancellationToken, ...).ConfigureAwait(false);`, with the same parameter names.
4. `return;` statements stay as they are in the helper; an `await` in the body keeps its
   `.ConfigureAwait(false)`.

**Only when:** the lambda assigns no local of the enclosing method and has no `ref`, `out` or `in`
capture; the helper has at most four parameters; the lambda returns no value (`Task` / `ValueTask` only);
the call-site `await` takes the `ConfigureAwait` value of the body's awaits (`false` when all are `false`)
and never introduces a `true` or default hop. The lambda stays `async`, so a delegate type that needs
`ValueTask` still binds.

**Before** (`GuideManager.PreCacheImages`):

```csharp
await Parallel.ForEachAsync(
    programs.Where(...).DistinctBy(p => p.Id),
    _cacheParallelOptions,
    async (program, cancellationToken) =>
    {
        // Re-check: limit may have been set by a parallel task since the LINQ filter ran.
        if (_schedulesDirectService.IsImageDailyLimitActive() && program.ImageInfos.All(...))
        {
            return;
        }

        for (var i = 0; i < program.ImageInfos.Length; i++)
        {
            // ... continue, return, await ConvertImageToLocal ...
        }
    }).ConfigureAwait(false);
```

**After:**

```csharp
await Parallel.ForEachAsync(
    programs.Where(...).DistinctBy(p => p.Id),
    _cacheParallelOptions,
    async (program, cancellationToken) =>
    {
        await PreCacheProgramImages(program, cancellationToken).ConfigureAwait(false);
    }).ConfigureAwait(false);

private async Task PreCacheProgramImages(BaseItem program, CancellationToken cancellationToken)
{
    // the body, unchanged
}
```

**Careful:** the helper can still be a *Bumpy Road* of its own (the loop inside); the step must score `UP`
and a further split of the helper is a Recipe LB or E step. Exceptions thrown in the body surface from the
same await as before, and the cancellation token is the one the lambda received.

**Evidence:** compiled under warnings as errors and compared with the original on 25,000 random inputs
(`Parallel.ForEachAsync` over programs with local and remote images, two `return` paths, a `continue`, an
`await` that throws at a random call, a token cancelled before the start, a service whose answer changes
with the number of calls; final state and effect log): 0 failures.

**Provenance:** 2026-12-20, `GuideManager.PreCacheImages` (7.31 to 7.37). Added by a task agent (Claude
Code, Claude Sonnet 5.5).

---
## Recipe DF - Deduplicate Copies That Differ in One Value-Returning Call

**Use when:** CodeScene reports *Code Duplication* on two or more `private` methods whose bodies are
identical apart from one call that produces a value (`_libraryManager.GetArtist(i, new DtoOptions(false))`
against `_libraryManager.GetStudio(i)`) and the member that receives the result.

**Not covered by:** Recipe D, whose single differing value is a constant, a type or a statement
that returns `void` (the `Action<T>` form), and whose type form needs the same call in every copy;
Recipe DX, for copies that differ in four or more values; Recipe LL, which lifts a lambda body
without merging copies.

**How:**

1. Add one `private` method (`private static` when the copies use no instance member apart from the
   one the lambda captures), placed after the last copy, with the parts common to all copies. It takes
   the input the copies work on and a `Func<TIn, T>` for the differing call, and returns what the
   copies computed (`Guid[]`). `T` is a generic parameter with the constraint that provides exactly the
   members the common part reads (`where T : BaseItem` for `.Id`). The body is the common part
   character for character, with the call replaced by `resolve(i)`.
2. Each copy keeps its own guard and its own assignment (`query.ArtistIds = ...;`), and calls the helper
   with a lambda that makes exactly the call its copy made, once per element, with the same arguments
   (`i => _libraryManager.GetArtist(i, new DtoOptions(false))`). The lambda captures `this` only; it
   captures no local that changes.
3. A `try` / `catch` around the call in the copies stays in the helper, around `resolve(i)`, so each
   exception is caught exactly where it was.

**Only when:** the copies are identical character for character apart from the call and the member
assigned; each lambda makes the same single call its copy made (same member, same overload, same
arguments); the call is made at the same moment (inside the same `Select`) as before, so a lazy query
stays lazy and the order of the calls is unchanged; the result type of every call derives from the
constraint type, and each public signature stays as it was. The guard runs with `--dedup`.

**Before** (`ItemsController`, `ApplyArtistNames` and `ApplyStudioNames`):

```csharp
query.ArtistIds = artists.Select(i =>
{
    try
    {
        return _libraryManager.GetArtist(i, new DtoOptions(false));
    }
    catch
    {
        return null;
    }
}).Where(i => i is not null).Select(i => i!.Id).ToArray();
// ... the same with GetStudio(i) assigned to query.StudioIds
```

**After:**

```csharp
query.ArtistIds = GetIdsOfNamedItems(artists, i => _libraryManager.GetArtist(i, new DtoOptions(false)));
query.StudioIds = GetIdsOfNamedItems(studios, i => _libraryManager.GetStudio(i));

private static Guid[] GetIdsOfNamedItems<T>(string[] names, Func<string, T> resolve)
    where T : BaseItem
{
    return names.Select(i =>
    {
        try
        {
            return resolve(i);
        }
        catch
        {
            return null;
        }
    }).Where(i => i is not null).Select(i => i!.Id).ToArray();
}
```

**Careful:** the helper is generic, so each call site binds `T` to the return type of its call
(`MusicArtist`, `Studio`); the call-site lambdas are not `static` when they read a field. Measured on
`ItemsController`: 6.64 to 7.05 (the whole *Code Duplication* group cleared, two pairs of methods).

**Evidence:** compiled under warnings as errors and compared with the original on 25,000 random inputs
(zero to five names, two derived result types, a service that throws at a random call and logs every
call; resulting id arrays and the call log): 0 failures.

**Provenance:** 2026-12-20, `ItemsController.ApplyArtistNames` and `ApplyStudioNames` (Code Duplication).
Added by a task agent (Claude Code, Claude Sonnet 5.5).

---
## Recipe DO - Deduplicate Copies That Differ in a Freshly Created Object and the Void Call Made on It

**Use when:** CodeScene reports *Code Duplication* or *Excess Number of Function Arguments* (several
overloads with the same parameter list) on two or more methods whose bodies are three statements: create
an object, hand it to one call on a field or parameter (`context.SetState(state)`), then make one `void`
call on the new object (`state.HandleRequest(request, context, Type, session, cancellationToken)`). The
copies differ in the type of the object and in the type of the request, so the call binds to a different
overload in each.

**Not covered by:** Recipe D, whose differing value is a constant, a type with the same call in every copy
(the generic form), or a statement on a field or `this` that a looked-up object receives (the `Action<T>`
form); here the object is created in the copy and the call is made on it, and its overload depends on the
request type; Recipe DF, whose differing call returns a value; Recipe DX, for copies with four or more
differing values.

**How:**

1. Add one `private static` generic method, placed after the last copy:
   `private static void SwitchStateAndHandle<TState>(TState state, IGroupStateContext context, Action<TState> handle) where TState : IGroupState`.
   `TState` is constrained to the type that the shared call (`context.SetState(state)`) accepts, and to
   nothing else. Its body is that call, character for character, then `handle(state);`.
2. In each copy, the three statements become one statement
   `SwitchStateAndHandle(new WaitingGroupState(LoggerFactory), context, waitingState => waitingState.HandleRequest(request, context, Type, session, cancellationToken));`:
   the creating expression moves, character for character, into the first argument; the lambda's
   parameter has the name the copy gave its local, and its body is the copy's `void` call, character for
   character.
3. Statements before the three (a guard that returns early, a comment) stay where they were.

**Only when:** the copies are identical apart from the created type, the request variable and the
overload that results from them; each lambda body is the one call its copy made, once, on the new object
only, with the same arguments; the new object is not read after the call (the copy had no later statement
using the local); the call returns `void` and contains no `await`, `ref` or `out` local; the creating
expression has no side effect that is ordered against another argument (passing it first evaluates it
first, as the local declaration did, and the shared call runs after it, as before); the lambda captures
parameters and `this` only, so it is not `static`; the helper has at most four parameters; every public
signature stays as it was. The guard runs with `--dedup`.

**Before** (`PlayingGroupState`, seven overloads of `HandleRequest`):

```csharp
public override void HandleRequest(SeekGroupRequest request, IGroupStateContext context, GroupStateType prevState, SessionInfo session, CancellationToken cancellationToken)
{
    // Change state.
    var waitingState = new WaitingGroupState(LoggerFactory);
    context.SetState(waitingState);
    waitingState.HandleRequest(request, context, Type, session, cancellationToken);
}
// ... the same with PausedGroupState (PauseGroupRequest) and IdleGroupState (StopGroupRequest)
```

**After:**

```csharp
public override void HandleRequest(SeekGroupRequest request, IGroupStateContext context, GroupStateType prevState, SessionInfo session, CancellationToken cancellationToken)
{
    // Change state.
    SwitchStateAndHandle(new WaitingGroupState(LoggerFactory), context, waitingState => waitingState.HandleRequest(request, context, Type, session, cancellationToken));
}

private static void SwitchStateAndHandle<TState>(TState state, IGroupStateContext context, Action<TState> handle)
    where TState : IGroupState
{
    context.SetState(state);
    handle(state);
}
```

**Careful:** the lambda is compiled at the call site, where `request` has its own static type, so the same
overload is chosen as before; the helper never calls `HandleRequest` itself. A new helper name must not
exist anywhere in the class or its base classes.

**Evidence:** compiled under warnings as errors in a scratch project and compared with the original on
30,000 random inputs (four request types with overloaded handlers, three state types created with an
effect log, a copy with an early return, an exception at a random call; effect log and exception): 0
failures. Measured on `PlayingGroupState`: 8.28 to 9.38.

**Provenance:** 2026-12-20, `PlayingGroupState.HandleRequest` (Code Duplication and Excess Arguments on
seven near-identical overloads). Added by a task agent (Claude Code, Claude Sonnet 5.5); first use
reported for review.

---
## Recipe TB - Split the Branches of a Try Method Into Try Helpers

**Use when:** CodeScene reports *Bumpy Road Ahead* on a `bool` method with an `out` parameter, whose last
statements are `if (c) { A } else { B }` followed by `return false;` (or `if (c) { A }` alone), where each
branch holds an `if` that assigns the `out` parameter and returns `true`, and otherwise falls through to
that `return false;`.

**Not covered by:** Recipe ETO, whose moved block returns on every path (here a branch falls through);
Recipe EH, whose helper may not assign the method's `out` parameter in the block (EH's one-constant form
has no `out` result); Recipe MN, which merges an `if` with no `else` and nothing else in the outer block;
Recipe XF, whose block writes locals read later.

**How:**

1. Move each branch (`A`, then `B`) to its own `private` method `bool TryFoo(<what it reads>, out <T> result)`,
   with the same name, type and attributes for `result` as the original's `out` parameter, placed after the
   original. The helper starts with a copy of the statement that gave the original's `out` parameter its
   starting value (`result = string.Empty;`), then the declarations that only that branch reads, then the
   branch's statements unchanged (each `return true;` stays), and ends with `return false;`.
2. The `if` / `else` becomes two statements of the form
   `if (c && TryFoo(<args>, out result)) { return true; }` for `A` and
   `if (!c && TryBar(<args>, out result)) { return true; }` for `B`; for a lone `if (c) { A }` only the first.
   The final `return false;` of the original stays.
3. The inner `if` of a branch, with its fall-through logging, moves with the branch (they are part of
   the branch's statements).

**Only when:** `c` is a `bool` parameter or a local that neither branch assigns, evaluated without a side
effect (so `c` and `!c` are each evaluated at most once per path as before, and the two conditions are
exact complements); the original assigns the `out` parameter only inside the branches, after the
starting value, so that on a path that falls through its value is still the starting value that each
helper assigns first; nothing between the end of a branch and the final `return false;` of the original;
no `await`, `yield`, `ref` or second `out` in the branches; each helper has at most four parameters
besides `result`; every public signature stays as it was. The guard runs as for Recipe E.

**Before** (`NetworkManager.MatchesBindInterface`):

```csharp
result = string.Empty;
// ... early returns ...
IPAddress? bindAddress = null;
if (isInExternalSubnet)
{
    var externalInterfaces = ...;
    if (externalInterfaces.Count > 0)
    {
        bindAddress = ...;
        result = NetworkUtils.FormatIPString(bindAddress);
        _logger.LogDebug("...", source, result);
        return true;
    }

    _logger.LogDebug("... trying internal addresses", source);
}
else
{
    bindAddress = ...;
    if (bindAddress is not null)
    {
        result = NetworkUtils.FormatIPString(bindAddress);
        _logger.LogDebug("...", source, result);
        return true;
    }
}

return false;
```

**After:**

```csharp
if (isInExternalSubnet && TryMatchExternalBindInterface(source, out result))
{
    return true;
}

if (!isInExternalSubnet && TryMatchInternalBindInterface(source, out result))
{
    return true;
}

return false;

private bool TryMatchExternalBindInterface(IPAddress source, out string result)
{
    result = string.Empty;
    IPAddress? bindAddress = null;
    // ... the external branch, unchanged ...
    return false;
}
```

**Careful:** an `out` argument writes the caller's own variable, so a value assigned before an exception is
the one the caller sees, as before. Nothing may read `result` between the two calls: the first helper
leaves it at the starting value when it returns `false`. Keep a statement such as the early
`return false;` guards of the original where they were. Measured on `MatchesBindInterface`: 9.24 to 9.38.

**Evidence:** compiled under warnings as errors in a scratch project and compared with the original on
30,000 random inputs (a list of interface records, both values of `c`, a branch with a fall-through log, a
branch that throws after assigning `result`, a seeded `out` value; result, return value, exception and
effect log): 0 failures.

**Provenance:** 2026-12-20, `NetworkManager.MatchesBindInterface` (two bumps, the external and the internal
branch). Added by a task agent (Claude Code, Claude Sonnet 5.5); first use reported for review.

---
## Recipe TG - Move a Lookup-and-Guard Prefix Into a Try Helper

**Use when:** CodeScene reports *Complex Method* (or *Bumpy Road Ahead*) on a method, usually a loop body,
that starts with two or more guards that leave it (`continue;`, `return;` or one constant) after lookups that
bind a local the rest of the method reads, and no second copy of the prefix exists for Recipe D to merge.

**Not covered by:** Recipe D (Try-helper prefix), which needs two or more identical copies; Recipe CI, whose
block writes no local read after it; Recipe EH, whose block is not a prefix that binds a local read later;
Recipe ETO, whose original method already has an `out` parameter; Recipe TB, which splits the branches of a
Try method.

**How:**

1. The prefix is the first statements of the method (or of the loop body), a run of lookups (`TryGetValue`,
   `GetValueOrDefault`, an `as` cast) each followed by `if (<null test or failed lookup>) { continue; }`
   (`return;`, or one constant), with nothing between them but the lookups.
2. Move the prefix into a new `private static bool Try<Name>(<the values it reads>, out <T> x)` (instance
   method when it reads an instance member), placed after the current method. `x` is the last local the
   prefix binds that the rest of the method reads, declared `[NotNullWhen(true)] out T? x` for a reference
   type and starting the helper with `x = null;` (`default` for a struct).
3. Locals the prefix binds that nothing after it reads (the intermediate `id`) are declared inside the helper.
4. Each guard's `continue;` becomes `return false;`; the end of the prefix is `return true;`.
5. The prefix at the call site becomes `if (!Try<Name>(..., out var x)) { continue; }` (`return;` or the
   same constant for a method), which leaves the same way the first failed guard left.
6. The helper is `static` when it reads no instance member, takes at most four parameters, and the lookups
   keep their order and arguments.

**Only when:** the prefix contains no `await`, `ref` or `out` local and no side effect other than the
lookups (the lookups are pure or the same calls run in the same order); exactly one local bound by the
prefix is read afterwards; `x`'s null-state after the guards is the only fact the rest of the method uses
(the helper returns `true` only when `x` is not null, which is exactly the original's
fall-through state).

**Before** (`NextUpService.CollectNextPlayed`):

```csharp
foreach (var seriesKey in query.SeriesKeys)
{
    if (!lastWatchedByDateInfo.TryGetValue(seriesKey, out var lastByDateId))
    {
        continue;
    }

    var lastByDateEntity = lastWatchedEpisodes.GetValueOrDefault(lastByDateId);
    if (lastByDateEntity is null)
    {
        continue;
    }

    // ... the rest reads lastByDateEntity
```

**After:**

```csharp
foreach (var seriesKey in query.SeriesKeys)
{
    if (!TryGetLastWatchedEpisode(lastWatchedByDateInfo, lastWatchedEpisodes, seriesKey, out var lastByDateEntity))
    {
        continue;
    }

    // ... the rest reads lastByDateEntity
}

private static bool TryGetLastWatchedEpisode(Dictionary<string, Guid> lastWatchedByDateInfo, Dictionary<Guid, BaseItemEntity> lastWatchedEpisodes, string seriesKey, [NotNullWhen(true)] out BaseItemEntity? lastByDateEntity)
{
    lastByDateEntity = null;
    if (!lastWatchedByDateInfo.TryGetValue(seriesKey, out var lastByDateId))
    {
        return false;
    }

    lastByDateEntity = lastWatchedEpisodes.GetValueOrDefault(lastByDateId);
    if (lastByDateEntity is null)
    {
        return false;
    }

    return true;
}
```

**Careful:** `x = null;` first is required (CS0177) and is the value the caller sees only when the call
returned `false`, where the caller leaves the method or the iteration without reading `x`. In a file with
`#nullable disable`, write `out T x` without `?`.

**Evidence:** compiled under warnings as errors and compared with the original on 30,000 random inputs
(missing key, missing entity, null entity; an effect log of every surviving iteration): 0 failures.
Measured on `NextUpService.CollectNextPlayed`: 9.63 to 9.68.

**Provenance:** 2026-12-21, `NextUpService.CollectNextPlayed` (the anonymous-type candidates list keeps
the loop body out of Recipes LB and LV). Added by a task agent (Claude Code, Claude Sonnet 5.5).

---
## Recipe MD - Merge a Nested If Through a Lookup Declaration

**Use when:** CodeScene reports *Bumpy Road Ahead* or *Deep, Nested Complexity*, and the nesting comes from
an `if` whose block holds one declaration of a reference-type value and an `if` that only tests it for
null: `if (A) { var x = E; if (x is not null) { S } }`.

**Not covered by:** Recipe MN, whose outer block holds nothing but the inner `if` (here the declaration
stands between them); Recipe G, which returns early where statements follow; Recipe P, which names a
condition without removing a nesting level. A comparison instead of the null test
(`var w = item.Width; if (w > 0)`, merged as `item.Width is var w && w > 0`) is not covered: it measured
*Complex Conditional* (three terms) and a lower score.

**How:**

1. Replace the outer `if`, the declaration and the inner `if` by one `if (A && E is { } x) { S }`, with `S`
   unchanged and the braces and indentation of a single `if`.
2. `A` and `E` are copied character for character, and no term is reordered: `E` is evaluated once, only when
   `A` is true, as before. A top-level `||`, `?:`, `??` or assignment in `A` is parenthesised (`(A1 || A2) &&
   E is { } x`); the same in `E` (`(E1 ?? E2) is { } x`). A call or member chain needs nothing.
3. **The pattern variable keeps the scope of the enclosing block, not of the `if`.** Two merged statements
   in one block that both declared `image` in their own braces cannot both declare it in a condition
   (CS0128), and a later use of that name would see the wrong one. Give each merged variable a name that
   occurs nowhere else in the method (`logoImage`, `artImage`) and use it in `S`; nothing else is renamed.
4. A comment between the two statements moves above the merged `if`.

**Only when:** neither `if` has an `else` branch; the outer block holds exactly the declaration and the
inner `if`; the declaration is `var x = E;` (or `T x = E;`) with `T` a reference type, or a nullable
reference type; the inner condition is exactly `x is not null`; `x` is read only in `S`; `E` has no `ref`
or `out` argument and no `await`; and no other variable of the method has the new name. Never for a
nullable value type (`int?`): there `is { } x` would declare an `int`, a different type.

**Before** (`DtoService.AddParentLogoArtAndThumbImages`, the logo block; the art and thumb blocks have the same shape):

```csharp
if (NeedsParentLogo(context.ImageTags, context.LogoLimit, dto))
{
    var image = allImages.FirstOrDefault(i => i.Type == ImageType.Logo);

    if (image is not null)
    {
        dto.ParentLogoItemId = parent.Id;
        dto.ParentLogoImageTag = GetTagAndFillBlurhash(dto, parent, image);
    }
}
```

**After:**

```csharp
if (NeedsParentLogo(context.ImageTags, context.LogoLimit, dto) && allImages.FirstOrDefault(i => i.Type == ImageType.Logo) is { } logoImage)
{
    dto.ParentLogoItemId = parent.Id;
    dto.ParentLogoImageTag = GetTagAndFillBlurhash(dto, parent, logoImage);
}
```

**Careful:** the merged condition has two `&&` terms; where `A` is itself long the step can bring *Complex
Conditional*: measure it, and use Recipe P on `A` if that smell appears. The lambda in `E` is unchanged and
captures what it captured before.

**Evidence:** compiled under warnings as errors in a scratch project and compared with the original on
25,000 random inputs times two shapes (two sibling blocks over an array lookup with a lambda; a single
block with a logged lookup; both values of `A`, a missing, a present and a repeated element; effect log of
every evaluation, the written members): 50,000 comparisons, 0 failures. A first scratch build also showed the
CS0128 of step 3.

**Provenance:** 2026-12-21, `DtoService.AddParentLogoArtAndThumbImages` (three such blocks: 3 bumps, file 8.95
to 9.09). Added by a task agent (Claude Code, Claude Sonnet 5.5); first use reported for review.

---
## Recipe HC - Hoist a Loop's Collection Expression Into a Local

**Use when:** CodeScene reports *Complex Conditional* (or *Complex Method*) on the header of a `foreach` or
`await foreach` whose collection expression carries the logical operators, typically the lambdas of a query
chain (`.Where(b => a && !b.X && !b.Y)`) that cannot become a predicate because a query provider translates
them.

**Not covered by:** Recipe P, which moves a boolean expression into a method (an Entity Framework lambda
cannot call a private method, and the operators sit in lambdas, not in a condition); Recipe E, whose new method
would have to return the anonymous type the query projects to; Recipe LL, which lifts a lambda body out of a
query that a provider does not translate.

**How:**

1. Declare a new local with `var`, `var x = <the collection expression>;`, as the statement directly before the
   loop. The expression is copied character for character, lambdas, line breaks and `.ConfigureAwait(false)`
   included.
2. The loop header becomes `foreach (<the same iteration variable> in x)` (`await foreach` stays `await
   foreach`). Nothing else in the loop changes.
3. The local's name occurs nowhere else in the method (a lambda of the method included).

**Only when:** the loop is a statement of a block (not the unbraced body of an `if`, `else`, loop or `using`, where
the declaration would change what the statement covers) and carries no label; the collection expression has a
natural type (`var` compiles), so the same `GetEnumerator` / `GetAsyncEnumerator` and the same iteration type bind;
nothing stands between the new declaration and the loop. The expression is evaluated exactly once, at the same
point, as the language evaluates a `foreach` collection expression once before the first iteration; lambdas in it
capture the same variables, so a counter that the body changes is still seen by a callback (the progress logger
of `WithPartitionProgress`). The collection expression must produce a new value: a method or query call chain
(ending, for example, in `.ConfigureAwait(false)`), an object creation, or any expression of reference type. It
must **not** be a variable or a `ref`-returning access of struct type (a local, parameter, field, array element,
property returning a struct held elsewhere, or a call returning by `ref`), and never an inline array: there the
loop works on the variable's own storage, and after the hoisting it would iterate a copy (a `foreach (ref var e
in buffer)` would write into the copy, and writes to the variable in the body would no longer be seen). For a
call result of struct type the value is copied into the local instead of a hidden temporary, and the enumerator
is obtained from it once, as before.

**Before** (`MoveExtractedFiles.PerformAsync`):

```csharp
await foreach (var result in context.BaseItems
                  .Include(e => e.MediaStreams!.Where(s => s.StreamType == MediaStreamTypeEntity.Subtitle && !s.IsExternal))
                  .Where(b => b.MediaType == MediaType.Video.ToString() && !b.IsVirtualItem && !b.IsFolder)
                  // ... Select, OrderBy, WithPartitionProgress, PartitionEagerAsync ...
                  .WithCancellation(cancellationToken)
                  .ConfigureAwait(false))
{
```

**After:**

```csharp
var results = context.BaseItems
                  .Include(e => e.MediaStreams!.Where(s => s.StreamType == MediaStreamTypeEntity.Subtitle && !s.IsExternal))
                  .Where(b => b.MediaType == MediaType.Video.ToString() && !b.IsVirtualItem && !b.IsFolder)
                  // ... unchanged ...
                  .WithCancellation(cancellationToken)
                  .ConfigureAwait(false);
await foreach (var result in results)
{
```

**Careful:** the expression trees a provider sees are the same, because the lambdas are not touched and are
still converted where they stand. The local keeps the collection object reachable until the end of the block
instead of the end of the loop; that changes no behaviour of the program, only how long the garbage collector
waits. A `ref struct` collection (`Span<T>`) cannot be a local of an `async` method; the compiler refuses that case.
The recipe does not make the code simpler: the operators in the lambdas still count toward the method's
complexity. It moves them out of the loop header, where CodeScene reports a *Complex Conditional*; say so when
you report a use.

**Evidence:** compiled under warnings as errors in a scratch project and compared with the original on 25,000
random inputs times three shapes (a synchronous LINQ chain whose `Where` lambda captures a counter the body
changes, with `break`; a struct enumerable with a logged `GetEnumerator`; an `await foreach` over an async
iterator with `WithCancellation` and `ConfigureAwait(false)` whose progress callback captures a counter the body
changes, with `break` or a cancellation at a random item; an exception thrown at a random point when the source is
created or while it is enumerated; effect log, result and exception compared): 75,000 comparisons, 0 failures. A
deliberately wrong variant (an extra `GetEnumerator` call on the hoisted struct) failed 25,000 of them.

**Provenance:** 2026-12-21, `MoveExtractedFiles.PerformAsync` (Complex Conditional, three `&&` in the Entity Framework
lambdas of the `await foreach` header; 9.24 to 9.68). Added by a task agent (Claude Code, Claude Opus 5.5); first use
reported for review.

---

## Recipe EF - Extract an Exit Helper That Returns the Action Result

**Use when:** CodeScene reports *Bumpy Road Ahead*, *Deep, Nested Complexity* or *Complex Method* in a
method of a controller (a class deriving from `ControllerBase`) that returns `ActionResult`,
`ActionResult<T>`, or a `Task` of one, and the block that would fix it (an `if`, an `if` / `else`, an
`if` / `else if` chain) has every path ending either in a `return` of an action result or by falling
through to the statement after it, where the returns differ (`NotFound("...")` on one path, `Forbid()` on
another).

**Not covered by:** Recipe EH step 3, which needs the same expression on every `return`; EH step 8 (the
null-sentinel form), which needs a non-virtual callee, while `NotFound`, `Forbid`, `BadRequest`,
`Unauthorized`, `StatusCode` and the other result factories of `ControllerBase` are `virtual`; EH step 4,
only for the last statement of a loop body; Recipe EA, for a block that awaits; Recipe ET, whose every path
returns; Recipes XR and XF, for a block that assigns locals read after it.

**How:**

1. Move the block to a new private instance method of the same controller that returns `ActionResult?`
   (synchronous, also when the action is `async`). Each `return e;` stays exactly as it is.
2. The end of the helper is `return null;`. The call site, where the block stood, is
   `var denied = Helper(...); if (denied is not null) { return denied; }`, the local named so that the
   name occurs nowhere else in the method (`denied`, `failure`). For `ActionResult<T>` the returned
   `ActionResult` converts implicitly, as the factory's result did.
3. Every `return e;` of the block returns either a call of a result factory of `ControllerBase` on the
   controller itself (`NotFound(...)`, `Forbid()`, `BadRequest(...)`, `Unauthorized()`, `NoContent()`,
   `Ok(...)`, `StatusCode(...)`, ...) or a `new` of a class deriving from `ActionResult`. ASP.NET Core
   implements each factory as `new <X>Result(...)`, so none returns `null`; check with `grep` that no
   class in the repository overrides the factory, hides it with `new`, or declares an overload of it in a
   base class between the controller and `ControllerBase` (such as `BaseJellyfinApiController`) unless every
   return of that overload is a `new`, and that the controller has no subclass here.
4. The declarations directly before the block whose locals only the block reads may move with it, in
   their order, as in Recipe EH step 6.
5. **Flip inside the helper.** When the block is `if (c) { A } else { B }`, the helper may begin with
   `if (!c) { B return null; }` (B's statements, then `return null;` where B fell through) followed by
   `A` unwrapped and the final `return null;`. The complement is written exactly as in Recipe G (`!(x > 0)`
   for a nullable comparison, or `x.IsEmpty()` for `!x.IsEmpty()`). Locals of both branches now share one
   scope; rename one only when the compiler requires it, and say so in the commit message.
6. The helper's parameters are the parameters and locals the block reads, in their order of first use; at
   most four (or a Recipe CX context).

**Only when:** the block contains no `break`, `continue`, `goto`, `yield` or `await`; assigns no local
or parameter that is read after it; its `return`s all satisfy step 3; and the method is an instance method of the
controller (the factories are called on `this`).

**Before** (`PlaylistsController.RemoveItemFromPlaylist`):

```csharp
var callingUserId = User.GetUserId();

if (!callingUserId.IsEmpty())
{
    var playlist = _playlistManager.GetPlaylistForUser(Guid.Parse(playlistId), callingUserId);
    if (playlist is null)
    {
        return NotFound("Playlist not found");
    }

    var isPermitted = playlist.OwnerUserId.Equals(callingUserId)
                      || playlist.Shares.Any(s => s.CanEdit && s.UserId.Equals(callingUserId));

    if (!isPermitted)
    {
        return Forbid();
    }
}
else
{
    var isApiKey = User.GetIsApiKey();

    if (!isApiKey)
    {
        return Forbid();
    }
}

try
{
```

**After:**

```csharp
var callingUserId = User.GetUserId();

var denied = GetRemoveItemsDenial(playlistId, callingUserId);
if (denied is not null)
{
    return denied;
}

try
{

private ActionResult? GetRemoveItemsDenial(string playlistId, Guid callingUserId)
{
    if (callingUserId.IsEmpty())
    {
        var isApiKey = User.GetIsApiKey();

        if (!isApiKey)
        {
            return Forbid();
        }

        return null;
    }

    var playlist = _playlistManager.GetPlaylistForUser(Guid.Parse(playlistId), callingUserId);
    if (playlist is null)
    {
        return NotFound("Playlist not found");
    }

    var isPermitted = playlist.OwnerUserId.Equals(callingUserId)
                      || playlist.Shares.Any(s => s.CanEdit && s.UserId.Equals(callingUserId));

    if (!isPermitted)
    {
        return Forbid();
    }

    return null;
}
```

**Careful:** without the flip of step 5 the helper takes the block's bumps with it, and the step measured
`FLAT` (`RemoveItemFromPlaylist`, 8.67 both ways); with it, `UP`. The null test relies on step 3: a
subclass that overrode a factory to return `null` would make the action continue where it returned
before, which is why the check for overrides and subclasses is part of the recipe. A factory called on
another object, or a method of the controller that wraps a factory, is not covered.

**Evidence:** compiled under warnings as errors (`latest-recommended` analyzers) in a scratch project that
derives real `ControllerBase` subclasses, and compared with the original on 25,000 random inputs times two
shapes (the `RemoveItemFromPlaylist` block with step 5, with a logged lookup, API-key check and removal
that may throw; an `ActionResult<string>` method whose block, with two moved declarations and a flipped
`if` / `else`, returns `BadRequest`, `StatusCode(413, ...)` or `Unauthorized()` built from block locals):
the result type, status code and value and the effect log, 0 failures. Two planted mutations (a missing
`return null;` after the flipped branch; a dropped statement before the end) were caught (3,108 and 6,362
failures).

**Provenance:** 2026-12-21, `PlaylistsController.RemoveItemFromPlaylist` (Bumpy Road Ahead, 2 bumps; EH
step 8 refuses because `NotFound` and `Forbid` are virtual). Proposed in the lane V report and approved by
the campaign owner. Added by a task agent (Claude Code, Claude Opus 5.5); first use reported for review.

---

## Choosing the next step

Work the task file's steps in order, with one exception. When a file is close to a file-level
smell (*Overall Code Complexity*, *Number of Functions in a Single Module*), each new method
uses up room that later steps need. Then measure the candidate applications on their own
first: apply one, run `codehealth_check.py`, revert, and so on for each. Commit the one with
the highest `UP` score, after all four checks. Say in your report that you chose this way.

A method that stops being a *Complex Method* can reveal *Large Method*, which was hidden while
the first smell was reported (R2-04 `GetVideoDirectPlayProfile`); a step that does so is `WORSE`
by the usual rule. Do not retry it; report the method as blocked until its line count falls.

---
## The verification loop

The loop is **fast** from phase 2 on (owner, 2026-12-11): the checks are scaled to what a step
can break, and nothing beyond them is run (no mutation analysis, no performance measurement).

**After every step**, before you commit it, run the four checks your task file lists. The
tools compare the working tree with `HEAD`, so they must run before the commit; to re-check a
commit you already made, add `--base HEAD~1`.

```bash
dotnet build <the project's .csproj, from your task file>
dotnet test tests/<the project's unit-test project, from your task file>
python tools/refactor_guard.py <file>
python tools/codehealth_check.py <file>
```

A step that changes another file, or a non-private signature under Recipe PO's public-method
exception, builds `Jellyfin.sln` instead of the project. A project with no unit-test project has
only the build, the guard and the measurement per step.

**At the end of a task**: `dotnet build Jellyfin.sln` with no new warning, and
`dotnet test tests/Jellyfin.Server.Integration.Tests --no-build`.

**Once per lane batch**, before its pull request: the full suite (`dotnet build Jellyfin.sln
--no-incremental`, then `dotnet test Jellyfin.sln --no-build`) and, where it is set up, the
acceptance suite. A failure there is traced to its commit and that commit is reverted.

`refactor_guard.py` extracts every numeric, string, and character literal from the file
before and after your change and compares them. A **removed** literal fails the check - it
means a constant was altered, or code carrying it was deleted. **Added** literals are only a
warning; a new guard clause can legitimately bring its own value.

Recipes D and S move or remove literals by design; check them with `--dedup` and
`--together` (see the recipes).

`codehealth_check.py` measures the file now and as committed, prints the smells that remain,
and ends with a verdict:

| Result | Action |
| --- | --- |
| Build fails | Fix it, or revert. Never commit a broken build. |
| Tests fail | `git checkout -- <file>`. No exceptions. Never change a test. |
| Guard FAILs | `git checkout -- <file>`. No exceptions. |
| `UP` | Keep it. Commit. Next method. |
| `WORSE` | The score rose, but a smell is new, a method got worse, or a new method has too many arguments. `git checkout -- <file>`. Next method. |
| `FLAT` or `DOWN` | `git checkout -- <file>`. Next method. |

The guard checks constants, not control flow, and the tests catch only some behaviour
changes. An inverted condition with no literal change can pass both - so they reduce risk,
they do not remove it. That is why each task file gives the file's mutation score, and why
the few files the tests barely cover are marked as such: there, the recipes are the only
protection.

**Name the recipe in a trailer.** Every refactor commit ends with a `Recipe: <code>` trailer
(`Recipe: CX`); a commit that applies two recipes under rule 1 carries one trailer line for
each. A playbook commit carries none. The campaign counts how often each recipe is used from
these trailers, so the code must be exactly the one in this playbook.

---
## Growing the catalogue

Phase 2 of the campaign (from 2026-12-11; campaign owner) opens the catalogue: any agent may add a
recipe when it meets a finding, or a recurring blocker, that no recipe reaches. Phase 1 grew by
numbered rules inside Recipe E, each adopted by the campaign owner; phase 2 grows by recipes.

**New recipe or amendment?** A change to the catalogue is a **new recipe** if any of these holds:

- (a) the code it applies to has a shape the existing recipe's *Before* does not show;
- (b) it produces a different kind of result than the existing recipe's *After*;
- (c) it targets a Code Health finding the existing recipe's *Use when* does not name;
- (d) it needs its own verification argument.

Otherwise it is an **amendment**: a relaxed precondition for the same transformation, a compiler or
analyzer workaround, or wording. **When in doubt, it is a new recipe.** A recipe has at most eight
numbered steps; a change that would need a ninth is a new recipe.

**Every recipe added from phase 2 on has these fields:** a code and a name, both chosen by whoever
adds the recipe (the code is one to three capital letters not used by another recipe here; the name
says what the transformation does, not where it was first needed); *Use when*; *Not covered by* (each
nearby recipe, and why it refuses this shape); *How* (at most eight steps); *Only when*, where the
steps have preconditions; *Before* and *After* from this repository; *Careful*; *Evidence*;
*Provenance* (date, the methods that motivated it, and who added it, with harness and model). The
five founding recipes (E, G, P, D, S) have no *Not covered by*.

**Adding a recipe.** Add it in its own commit (`playbook: add Recipe <code> - <name>`), before the
refactor commits that use it, with a row in *Changes to this playbook*. A new recipe, and an
amendment that changes what a recipe may move, is compiled under warnings as errors and compared
with the original on at least 20,000 random inputs before its first use, as every rule adopted in
phase 1 since 2026-10-18 was; the row gives the count and the failures (there must be none). A
recipe that cannot be checked that way says so in its *Evidence*, and its first use is reported for
review.

**What stays the owner's.** The three rules, *Absolutely forbidden* and the verification loop are
not changed by an agent: propose a change in your report. A recipe never relaxes a prohibition.

**Recipes come from Jellyfin.** Do not look for recipes in other campaigns' playbooks or branches;
a new recipe comes from what you find in this codebase.

---
## Changes to this playbook

The founding version restated the five founding recipes of the 3SX campaign (3sx commit
`fea568087`) for C#. Every change since is listed here with the evidence behind it. Rows up to
2026-10-22 are phase 1 and name the numbered rules of Recipe E as they were then; the codes of the
recipes those rules became are in Recipe E's table (rule 7 is ET, 10 CI, 11 SS, 12 CX, 13 XL,
14 PO, 15 XR, 16 EH, 17 OR). "Rule 1" and "Rule 2" in those rows are the three rules at the top.

| Date | Change | Evidence |
| --- | --- | --- |
| 2026-10-16 | Recipe P: an `out` variable the expression already declares becomes an `out` parameter of the predicate. | Calibration probe, R32 `FFProbeHelpers.GetDictionaryDateTime`: all three agents (Claude Haiku, Sonnet and Opus) needed it, applied it, and asked independently whether P allows it. Decided by the campaign owner. |
| 2026-10-16 | Rule 1: one commit may apply the same recipe several times within the same method. | First backlog batches: agents already made several extractions per method and commit (R13, R19, R22). R14's first agent expected its two mapping `switch` expressions to score UP only if extracted together; the rerun under this rule measured FLAT (each extracted switch is itself a Complex Method), so R14 is not evidence for it. Decided by the campaign owner. |
| 2026-10-16 | Recipe D: a duplicate spread over several methods is deduplicated in one commit; an identical copy CodeScene does not report may reuse a helper extracted earlier from the same file. | R17 `EncodingJobInfo`: deduplicating one of three methods per commit is FLAT, all three at once UP (8.54 to 9.09). R18 `DotIgnoreIgnoreRule` and R14 `HlsCodecStringHelpers`: identical copies needed a second helper with the same body, because reuse counted as Recipe D without a duplication report. Decided by the campaign owner. |
| 2026-10-16 | Rule 2: a step that raises the score but brings a smell category new to the file, or raises the number of an already flagged method, is reverted (`codehealth_check.py` verdict `WORSE`). | CodeScene's PR gate on part 1 (#9) rejected two such steps although each file improved: R15 `PathExtensions` (Complex Method in `GetAttributeValue`, cc 27 to 31) and R14 `HlsCodecStringHelpers` (new String Heavy Function Arguments). Decided by the campaign owner; the two steps stay. |
| 2026-10-17 | Nullable flow analysis: a predicate parameter that the expression null-checks gets `[NotNullWhen]`; a member path checked before the moved code is passed as its own non-nullable parameter. | Recipes P and E failed to compile on CS8629 or CS8602 in R01, R02, R03, R04, R06 and R07 (for example R07 `AppendDvString` and `GetOutputVideoCodecLevel`, R06 `ApplyVideoOutputSettings`, R03 `DeleteItem`). R05 applied `[NotNullWhen(true)]` to `IsLossyAudioBitrate`, which compiled and passed all checks; R06 proposed passing `state.VideoRequest` as a parameter. Decided by the campaign owner. |
| 2026-10-17 | Recipe S: also when *Number of Functions in a Single Module* blocks Recipes E and P; never first, but no longer only last; steps continue on the split-off files. | R04 `ProbeResultNormalizer`: every E or P step after step 5 scored DOWN on that smell; the split scored UP (4.83 to 8.41). R05 `DynamicHlsController` and R02 `StreamBuilder` split likewise; in R02, seven steps that were FLAT before the split scored UP after it. R01 `GetHwaccelType` (E WORSE twice) and R03 stalled on the same smell without a split. Decided by the campaign owner. |
| 2026-10-17 | Recipe E: a block that sets a flag on some paths passes the flag in and returns it; a trailing loop whose `return` statements end the method moves with the final `return`. | R03 `SavePeopleMetadataAsync` and `FillMissingEpisodeNumbersFromPath`; R02 `SelectMostEfficientSubtitleStreamIndex` and `SelectFirstSupportedContainer`. Both shapes were reviewed as equivalent and landed in part 3 (#11). Decided by the campaign owner. |
| 2026-10-17 | Rule 2: a step that creates a method with *Excess Number of Function Arguments* is `WORSE`. | R07 added helpers with 6 and 7 arguments (`AppendBitrateVariantPlaylists`, `AppendCompatibilityPlaylists`), R05 one with 9 (`StartTranscodingForSegment`), R01 one with 5 (`HasMissingScaleInput`). They passed as UP because the file already had the category. Decided by the campaign owner. |
| 2026-10-17 | Recipe D: copies that differ only in a type become one generic helper whose constraints provide exactly the operations the copies use. | R2-06 `ConditionProcessor`: `CompareInt` and `CompareDouble` were identical apart from `int`/`double`; one `Compare<T>` with `IEquatable<T>` and `IComparisonOperators<T, T, bool>` scored UP (7.35 to 7.57) with all checks passing. Decided by the campaign owner. |
| 2026-10-17 | Choosing the next step: near a file-level smell, measure the candidate applications alone and commit the best `UP` one, instead of strict task order. | R2-11 `ProbeResultNormalizer.Itunes`: the file had room for one more method before *Overall Code Complexity*; step 1 used it for +0.02 (7.98 to 8.00), while step 4 alone measured 8.18. Every later step was then DOWN. R2-02 likewise found any 3 of 17 extractions, never 4, could score UP. Made under the campaign owner's mandate of 2026-10-17 to evolve the playbook; not individually reviewed. |
| 2026-10-17 | `codehealth_check.py`: a step that adds a parameter named with `@` (verbatim identifier) is `WORSE`, because CodeScene skips such methods and the score cannot be trusted. | R2-10 `DynamicHlsController.Video`: extracting a DTO initializer into a 53-argument helper with `bool? @static` and `string? @params` measured UP (7.98 to 8.52) because the method was missing from the review; renamed on a scratch copy it measured 8.01 with the helper flagged. The agent caught it and reverted. No landed step has such a parameter (checked over the whole campaign diff). |
| 2026-10-17 | Recipe E rule 7 generalised: a tail of the method whose every path ends in `return` or `throw` (a loop plus the final return, a chain of `if (...) { return X; }`, a block that returns on every path) may be extracted as one method called as `return M(...)`; a variable the tail assigns before reading it is declared inside the new method with its original type. Rule 9: the extracted block need not be nested; a run of statements forming one step is enough. | Trailing `if` chains blocked work in R07 `GetPlaylistAudioCodecs`, R2-05 `GetOutputFileExtension`, R2-08 `GetPathProtocol`, R2-09 `GetPlaylistAudioCodecs`, R2-03 `RegisterItem`, R2-04 `GetOptimalAudioStream` and `GetAudioDirectPlayProfile`. R2-01 already extracted return-on-every-path blocks (`GetAudioVbrModeParam`, `GetBitStreamArgs`, `GetSwScaleFilter`, `GetVideoBitrateParam`, `GetHwTonemapFilter`, where `args = ...` became a declaration) and asked for a ruling. R2-04 and R2-03 (`LogDirectPlayEligibility`, `DeleteItemPath`) extracted single statements that carried `??` complexity. Adopted by the campaign owner. |
| 2026-10-17 | Recipe P: the expression need not be built from `&&` and `||`; a boolean that carries its complexity in `??`, `?:` or `?.` is a predicate. | R2-04 `IsAudioBitrateLimitExceeded` wraps `IsBitrateLimitExceeded(item, options.GetMaxBitrate(true) ?? 0)`; it scored UP. Adopted by the campaign owner. |
| 2026-10-17 | Nullable flow analysis, case 3: for a nullable-valued property null-checked inside the expression, the guard terms of the object stay first at the call site and the property is passed as a `[NotNullWhen]` parameter. Compile-tested in a scratch project: it builds with warnings as errors, and without the attribute fails with CS8629. | R2-09 `GetOutputVideoCodecLevel` (`state.VideoStream.Level`) and `GetOutputAv1BitDepth` (`state.VideoStream.BitDepth`); R2-03 `UpdateDateBasedEpisodeNumbers` (`episode.Year`, `Month`, `Day`). Adopted by the campaign owner. |
| 2026-10-17 | Recipe S: also when *Overall Code Complexity* blocks every new method; at most two groupings, and a file with no grouping that scores `UP` is reported as blocked. | R2-11 `ProbeResultNormalizer.Itunes`: the file had room for one more method, then every E or P step scored DOWN. R2-02 `ApplyTranscodingConditions`: a fourth extraction brings three smells at once. R2-03: every grouping that clears *Number of Functions* brought *Low Cohesion*. Adopted by the campaign owner. |
| 2026-10-17 | Recipe D: blocks or loops that differ in a single constant or enum member may be merged into one helper taking that value, even when CodeScene reports no *Code Duplication*. | R2-11 `ProcessPairs`: three `foreach` loops that differ only in `PersonKind`. Adopted by the campaign owner. |
| 2026-10-17 | Choosing the next step: a step that reveals *Large Method* is `WORSE`; do not retry, report the method as blocked. | R2-04 `GetVideoDirectPlayProfile`: reducing it from a Complex Method showed Large Method (81 lines), 7.79 to 8.29 was WORSE. |
| 2026-10-17 | Rule 1: a single recipe may be applied the same way to several methods of one file in one commit when each application alone is `FLAT` and together they score `UP`, as Recipe D already could. | R3-22 `DynamicHlsHelper.Codecs`: nullable case 3 on `GetOutputVideoCodecLevel` and on `GetOutputAv1BitDepth` was `FLAT` each (the guard terms stay behind), `UP` together (8.54 to 9.09); the agent did not commit it because the rule allowed multi-method commits only for Recipe D. Same shape as R17 `EncodingJobInfo` (one of three methods per commit FLAT, all three UP). Made under the campaign owner's mandate of 2026-10-17 to evolve the playbook; not individually reviewed. |
| 2026-10-17 | Recipe S: a split that scores `FLAT` (never `DOWN`) is kept as a pair with the step it enables, when the pair scores `UP` against the score before the split; *Primitive Obsession* counts as a file-level smell for this. | R3-33 `StreamBuilder.VideoStream`: a split of small methods scored FLAT (8.67), and then six extractions that were DOWN before (7.70 to 7.73) scored UP (8.72 to 8.75). R3-27 `ProbeResultNormalizer`: a second split FLAT (8.54), with the predicate step on top 8.79 UP. Both agents correctly did not commit the pair under the old wording. Made under the campaign owner's mandate of 2026-10-17 to evolve the playbook; not individually reviewed. |
| 2026-10-17 | Recipe D: an identical copy may call a helper that lives in another part of the same partial class, when the helper is not widened and its body is identical to the copy. | R3-05 `EncodingHelper.IntelFilters`: `GetIntelVidFilterChain` called `IsQsvOclSupported`, `IsIntelDx11OclSupported` and `IsIntelVaapiOclSupported` from `EncodingHelper.HwDecoders.cs` (bodies identical, checked); R2-01 `EncodingHelper` did the same across its split files and asked for a ruling. Made under the campaign owner's mandate of 2026-10-17 to evolve the playbook; not individually reviewed. |
| 2026-10-18 | Recipe P: the predicate may take a leading run of the terms of an `||` or `&&` chain, the remaining terms staying at the call site in order. | R3-03 `EncodingHelper.VideoEncoderParams` `IsGopOnlyKeyFrameEncoder`: the first seven of eleven `||` terms became `IsGopOnlyH264OrHevcKeyFrameEncoder` (+0.17); the agent asked for a ruling. Nullable case 3 already used the same shape for `&&` chains. Made under the campaign owner's mandate of 2026-10-17 to evolve the playbook; not individually reviewed. |
| 2026-10-18 | Recipe E rule 10: a block inside a loop that ends in `continue` on some paths moves to a `bool` method (`continue` becomes `return true`, falling out becomes `return false`, the call site is `if (Helper(...)) { continue; }`). | Blocked `ApplyTranscodingConditions` (10 case guards), `ProbeResultNormalizer.Itunes` (`if (reader.IsEmptyElement) { reader.Read(); continue; }` in three methods; R3-19). Blocks that mix `continue` with `return` (`GetExternalSubtitleProfile`) are not covered. Compile-tested and compared with the original on 20,000 random inputs. Adopted by the campaign owner. |
| 2026-10-18 | Recipe E rule 11: a suffix of the arms of a large `switch` expression, with the discard arm, moves to a helper; the original gets `_ => Helper(x)`. | Mapping switches blocked `DownMixAlgorithmsHelper.GuessLayoutFromChannelCount` (cc 11), `GetTranscodeReasonForFailedCondition` (cc 28), `GetExtraTypeNameKey` (cc 14), `HlsCodecStringHelpers` level and profile switches (cc 13 each), `AppendVaapiCompressionLevel`, `AppendSvtAv1Preset`. Compared with the original on 20,000 random inputs, including a `when` guard and a `throw` arm. Adopted by the campaign owner. |
| 2026-10-18 | Recipe E rule 12: a private readonly record struct carries the shared read-only inputs of a block that needs more than four values; the moved code reads `context.X`. | The sw-decoder, hw-scale and subtitle blocks of `GetIntelQsvDx11VidFiltersPrefered`, `GetIntelQsvVaapiVidFiltersPrefered`, `GetAmdDx11VidFiltersPrefered`, `GetNvidiaVidFiltersPrefered`, `GetAppleVidFiltersPreferred`, `GetRkmppVidFiltersPrefered` and the three Vaapi methods need 8 to 17 shared values; every extraction was WORSE on Excess Number of Function Arguments (R3-05, R3-06, R3-31, R3-37, R3-38, R3-40; R2-01). Agents also asked for it (R3-05, R3-37, R3-40). Compiled under warnings as errors and compared with the original on random inputs. Adopted by the campaign owner. |
| 2026-10-18 | Recipe P: an `out` variable assigned only on some paths is allowed, the predicate starting with `x = default;` for each such parameter; and a predicate may be a local function when the expression calls a local function. | CS0177 blocked `GetAspectRatio` and `IsNearSquarePixelSar` (R3-24), `FetchWtvInfo` (R04), `GetH26xOrAv1Encoder` and `GetMjpegEncoder` (R01); a local-function predicate scored 8.26 UP on `PrepareExtra` (R3-17) but was held back. Both compiled under warnings as errors and behaved identically on random inputs. Adopted by the campaign owner. |
| 2026-10-18 | Recipe D: copies that differ in two values may be merged into one helper of at most four parameters. | `PathManager.GetAttachmentFolderPath` and `GetSubtitleFolderPath` differ in the cache base path and a log-message literal (R3-52). Adopted by the campaign owner. |
| 2026-10-18 | Rule 1: a pair of steps of two different recipes in one file, each alone FLAT and together UP, may be one commit, naming both recipes. | R3-04 `EncodingHelper`: a predicate on the `preventHlsAudioCopy` initializer (FLAT) plus an extraction in `GetInputModifier` (FLAT) scored 7.55 together (from 7.32). Adopted by the campaign owner. |
| 2026-10-18 | Recipe E rule 10: the block may contain a `switch` statement of its own (its `break`s stay, each `continue;` in it becomes `return true;`). | Blocked `ReadFromDictNode`, `ReadPlistRoot`, `ReadValueArray` (R4-33: four steps all FLAT, deep nesting stayed) and the case guards of `ApplyTranscodingConditions` (R4-02: the fourth guard made `ApplyTranscodingConditions` Complex Method cc 66, WORSE). Compiled under warnings as errors and compared with the original on 20,000 random inputs. Adopted by the campaign owner. |
| 2026-10-18 | Recipe E rule 11 also covers a `switch` statement whose sections return: a suffix of the sections moves with `default:`. | `GetTranscodeReasonForFailedCondition` (R4-23: probe DOWN 8.94 to 8.87, both halves cc 15-16, so the split point must be measured), `IsVideoConditionSatisfied` (R4-07, cc 21, 19 sections), `ApplyTranscodingConditions` (R4-02, cc 66). Compiled and compared on 20,000 random inputs. Adopted by the campaign owner. |
| 2026-10-18 | Recipe E rule 12: up to two context structs per method, one per family of blocks; the whole statement that holds the block moves, guard included. | One struct per method was full at 12 members in every EncodingHelper filter method (R4-09, R4-35, R4-36, R4-05, R4-19), leaving the decoder blocks (12 to 17 values) blocked; moving the whole `if (hasSubs)` statement instead of its inside is what removed the bumps (R4-09, R4-35, R4-36). Compiled and compared on 20,000 random inputs. Adopted by the campaign owner. |
| 2026-10-18 | Recipe E rule 13: the tail of an `if` / `else if` chain moves to a helper (`else { x = Helper(...); }` or `else { return Helper(...); }`). | Used already by R4-03 under rules 7 and 9 on `GetEncoderParam`, `AppendLevelParam` and `NormalizeTranscodingLevel` (6.85 to 8.03, Bumpy Road gone); also the shape of `GetHwDeviceAndDecoderArgs` (R4-06, still six bumps). Compiled and compared on 20,000 random inputs. Adopted by the campaign owner. |
| 2026-10-18 | Recipe D: a logging message template is never a value moved into a helper parameter (CA2254). | R4-48 `PathManager`: the two-value merge adopted earlier the same day fails the build with CA2254, so no step was possible. Correction of the earlier row. Made under the campaign owner's mandate. |
| 2026-10-19 | Recipe E rule 11 also covers a `switch` statement whose sections end in `break` (no `return`): a suffix of the sections, with `default:`, moves to a helper switch, each section keeping its `break`. | Measured in round 5: `ApplyParam` (R4-18, 34 sections) and `ApplyTranscodingConditions` (R4-02) are void switches of this shape. Compiled with warnings as errors and compared with the original on 20,000 random inputs (0 failures). Made under the campaign owner's mandate, not individually reviewed. |
| 2026-10-19 | Recipe E rule 13 also covers a void tail: branches that only add to or change objects passed in (no assigned local read afterwards) move to a void helper, called from `else { Helper(...); }`. | Round 5: the Amd vaapi branch of `EncodingHelper.VaapiFilters` (R4-05, 7.86 UP as a void tail, not committed under the old rule). Compiled with warnings as errors and compared with the original on 20,000 random inputs (0 failures). Made under the campaign owner's mandate, not individually reviewed. |
| 2026-10-21 | Recipe E rule 12: a helper may take both structs of its method; the guard may stay at the call site when the whole statement needs more than fifteen values; a struct construction is written on one line. | Round 5: the Amd and Intel decoder chains of `EncodingHelper.VaapiFilters` (R4-05: 7.95 and 7.90 UP, but the helper read both structs), the sw-decoder and hw-scale blocks of `EncodingHelper.RkmppFilters` (R4-19: 9.12 and 9.13 UP, whole statements need 16 values), the Intel software-decoder block (R4-09: 16 values), and the layout finding of R4-36. Parameter plumbing only: no statement changes. Not adopted: `??` defaults in Recipe P (no run gained), a larger member cap. Made under the campaign owner's mandate, not individually reviewed. |
| 2026-10-21 | Recipe E rule 12: one struct per family of blocks, at most three per method (it was two). | Made AFTER the fact: two commits already landed broke the old wording, which the coordinator missed when landing them: `GetNvidiaVidFiltersPrefered` (R6-41) and `GetRkmppVidFiltersPrefered` (R6-29) each build three structs, one per family (subtitles, software decoder, hardware decoder). A third held candidate (R6-42, `GetAmdDx11VidFiltersPrefered`, 9.52 to 9.56) has the same shape. Each struct still serves one family and is constructed once; the change is parameter plumbing. Made under the campaign owner's mandate, not individually reviewed. |
| 2026-10-21 | Recipe D: the two branches of an `if` / `else` that differ only in one value become one body after choosing the value with `?:`. | Found in `PathExtensions.AttributeValueSearch` (the `shortAttr` / `attribute` branches; a `ref`/`out` helper would need five parameters, which CodeScene flags). Measured there (R6-44): FLAT, because the file's smell is cyclomatic complexity and the `?:` counts like the `if`; the recipe text was corrected the same day to say it helps only where it removes nesting. Compiled under warnings as errors (string and `ReadOnlySpan<char>` forms) and compared with the original on 20,000 random inputs: 0 failures. Made under the campaign owner's mandate, not individually reviewed. |
| 2026-10-21 | Recipe E rule 14: a parameter object for a private method (a contiguous run of its parameters, in order, becomes a private readonly record struct; call sites build it in place). | 31 of the 61 scope files below 10.00 carry Excess Number of Function Arguments; where the method is private (all of `StreamBuilder.cs`'s, `StreamBuilder.TranscodingConditions`, `EncodingHelper.StreamCopy`, `StreamBuilder.VideoStream`, `UserViewManager`, the helper files), no other recipe can remove it. Compiled under warnings as errors and compared with the original on 20,000 random inputs, including a trace of the order in which call-site arguments are evaluated: 0 failures. Public and protected signatures stay frozen. Made under the campaign owner's mandate, not individually reviewed. |
| 2026-10-21 | Recipe E rule 14 extended: overloads of the same name are allowed; a parameter the method assigns is first copied into a local; at most two runs per method. | `UserViewManager.GetUserView` (a public overload of the same name; the private step scored 9.68 UP on a scratch copy) and `StreamBuilder.VideoStream.BuildStreamVideoItem` (9 parameters, `audioStream` assigned inside). Compiled under warnings as errors and compared with the original on 20,000 random inputs, with two runs, an assigned parameter, a public and a private overload of the same name, and an evaluation-order trace: 0 failures. Made under the campaign owner's mandate, not individually reviewed. |
| 2026-10-21 | Recipe S: a file may be split into up to four new files (it was at most two groupings), when the original and every new file reach 10.00 and the methods move unchanged. | Made AFTER the fact, like the rule 12 change the same day: a split agent working toward the campaign owner's goal of 10.00 for every scope file split `EncodingHelper.HwSupport`, `AudioParamHelpers`, `Bitrate` and `ProbeResultNormalizer.MediaStream`, `Video` into 13 new files (two to four each); every one- or two-file grouping it measured left the original or a new file below 10.00. All 18 files now score 10.00, the guard passes with `--together`, and no method body changed. The cost is more files; the backlog row lists them. Made under the campaign owner's mandate, not individually reviewed. |
| 2026-10-21 | Recipe E rule 11, mixed sections: a switch statement directly followed by `return v;` may have sections ending in `return` or `break`; a suffix of whole sections (or a single section, its `break` becoming the helper's final `return v;`) moves to a helper ending in the same `return v;`. | Proposed by the agent on `StreamBuilder.TranscodingCases.TranscodingCaseIsSkipped` (cc 44 to 27 with per-section helpers, a suffix split measured 9.63 UP); the per-section form was landed the same day as rules 7/9 after the coordinator checked that only `return false;` follows the switch. Compiled under warnings as errors and compared with the original on 20,000 random inputs: 0 failures. Made under the campaign owner's mandate, not individually reviewed. |
| 2026-10-21 | Recipe E rule 15: a block that writes two or three locals read later moves to a method that takes and returns their values in a private readonly record struct (an exception to step 4's "no result class"). | The most common remaining blocker: `JobLogger.ParseLogLine` (percent, transcodingPosition; measured 10.00 in this form, 9.68 DOWN with plain parameters), `UserDataManager.UpdatePlayState` (whose round-5 tuple return this replaces in spirit), `PathExtensions.AttributeValueSearch` (attributeIndex, attributeEnd). Compiled under warnings as errors and compared with the original on 20,000 random inputs: 0 failures. Made under the campaign owner's mandate, not individually reviewed. |
| 2026-10-21 | Recipe E rule 15 in a loop: the whole loop body may hold `continue` (each becomes a return of the current values), or a block may carry a `Skipped` flag in its result (each `continue` returns the flag set; the call site continues after assigning the locals). Rule 9: a block that calls a local function becomes a local function. | `ProbeResultNormalizer.Itunes.ReadFromDictNode` (9.09 to 10.00 on a scratch copy), `PathExtensions.AttributeValueSearch` (10.00 on a scratch copy with the flag form), `LibraryManager.Extras.FindExtraCandidates` (9.38 to 10.00 on a scratch copy with a local function). Both loop forms compiled under warnings as errors and compared with the original on 20,000 random inputs: 0 failures. Made under the campaign owner's mandate, not individually reviewed. |
| 2026-10-21 | Recipe E rule 11 mixed sections: the trailing `return v;` is left out of a method whose remaining sections all return. | `StreamBuilder.TranscodingCases` (R6, Opus): a second split, and the split that would move the "Not supported yet" section, both failed to build with CS0162 (unreachable code) because the rule required the `return v;` in every method of the chain. Removing a statement the compiler proves unreachable changes no behaviour. Made under the campaign owner's mandate, not individually reviewed. |
| 2026-10-21 | Recipe E rule 15, Skipped form: a local declared inside the block and read after it may be a result member, declared at the call site from the result. | `PathExtensions.AttributeValueSearch` (`attributeCloser`; the block scored 10.00 on a scratch copy). Compiled under warnings as errors and compared with the original on 20,000 random inputs: 0 failures. Made under the campaign owner's mandate, not individually reviewed. |
| 2026-10-21 | Recipe E rule 16 (new): an exit helper for a block whose paths either leave the method or fall through; three forms (void `return;`, one constant, any expression as the last statement of a loop body with a `(Returned, Value)` struct). | Reported as the blocker by all three agents of the second Opus batch: `LibraryManager.RegisterItem` (void `return;`), `EncodingHelper.HwDecoders.GetHwaccelType` (`return null;` at nesting 4), `StreamBuilder.Subtitles.GetExternalSubtitleProfile` (`return profile` mixed with `continue`). Compiled under warnings as errors and compared with the original on 20,000 random inputs for each form, with side effects inside the block and a returned `null` in the third form: 0 failures. Made under the campaign owner's mandate, not individually reviewed. |
| 2026-10-21 | Recipe E rule 14: two private methods with identical runs may share one struct, and a method may pass the struct it received on to another method that takes the same struct. | Made AFTER the fact for the sharing part: `DynamicHlsHelper` (`PlaylistVariantParts` shared by `AppendPlaylist` and `AppendDoviPlaylist`) was landed with one shared struct. Both are parameter plumbing: a `readonly record struct` is copied by value, so the callee sees the same values. Forwarding was proposed for `StreamInfo` (`AddSelectedSubtitleProfiles` to `AddSubtitleProfiles`), which was landed with a new struct built from `parts.X`. Made under the campaign owner's mandate, not individually reviewed. |
| 2026-10-21 | Recipe E rule 16: the declarations directly before the block that only the block reads may move with it. | Made AFTER the fact: `StreamBuilder.Subtitles.GetExternalSubtitleProfile` (9.24 to 9.68) moved `bool isVobSubMksProfile = ...;` with the `if` it feeds, which keeps the helper at four parameters; the declaration runs at the same point, in the same order. Made under the campaign owner's mandate, not individually reviewed. |
| 2026-10-21 | Recipe E rule 16: a note that it is often FLAT on a block at the top of a void method. | `LibraryManager.RegisterItem`, the case it was written for, measured FLAT: the two bumps moved into the helper. It scored UP where the block sat in a loop (`StreamBuilder.Subtitles`, 9.24 to 9.68) or at depth 2 (`EncodingHelper.HwDecoders`, 8.54 to 9.38). Wording only. |
| 2026-10-21 | Recipe E rule 14 for Primitive Obsession and String Heavy Function Arguments: a run of two or more parameters with a primitive, in a private method of any parameter count, may become a struct; such steps may be one group in one commit. | The campaign owner asked to remove every smell that does not need a public API change. *Primitive Obsession* is left in most `EncodingHelper` parts, `StreamInfo`, `StreamingHelpers.Params` and others. Measured on 20 scratch files through the MCP server: the smell appears when more than about ten function arguments are primitive and they are more than about 30 % of all arguments (12 of 40: no; 13 of 40: yes; 10 of 20: no; 26 of 80: yes; 20 of 80: no); `bool`, `string`, `int?`, `long`, `double` and `string[]` count, an enum, a `readonly record struct` and a class do not. A single step rarely crosses the threshold, hence the group. The structs are parameter plumbing, as in rule 14. The cost is more small types; the rule asks for names that describe the values. Made under the campaign owner's mandate, not individually reviewed. |
| 2026-10-21 | Recipe E rule 12: at most four structs per method (one per family). | `EncodingHelper.IntelFilters.GetIntelQsvDx11VidFiltersPrefered` (cc 14) already has three; the output tail that brought its Vaapi sibling down needs a fourth (the output family). Parameter plumbing. Made under the campaign owner's mandate, not individually reviewed. |
| 2026-10-21 | Recipe E rule 15: a `Stopped` flag for `break`, like `Skipped` for `continue`. | `LibraryManager.GetCollectionFolders` (2 bumps): the loop body assigns `item` and breaks. Compiled under warnings as errors and compared with the original on 20,000 random parent/owner chains: 0 failures. Made under the campaign owner's mandate, not individually reviewed. |
| 2026-10-21 | Recipe E rule 17 (new): stacked case labels that only break (or return one constant) become an `is A or B or ...` predicate before the switch. | `StreamBuilder.TranscodingCases.IsUnsupportedPropertyCaseSkipped` (cc 11): eight "not supported yet" labels set a floor no split can lower. Measured through the MCP server: an `is` pattern with nine `or` alternatives adds nothing to cyclomatic complexity, while ten `||` terms give cc 10. Compiled under warnings as errors and compared with the original on 20,000 random inputs: 0 failures. Made under the campaign owner's mandate, not individually reviewed. |
| 2026-10-21 | Recipe P: a pattern variable in the condition becomes an `out` parameter of a `[NotNullWhen(true)]` predicate (`t = x as T`), or of a Try-predicate for a guarded prefix (`t = G ? e as T : null`). | `UserViewManager.OrderViews` and `LibraryManager.SetTopParentIdsOrAncestors` (Complex Conditional, listed as not covered). For a reference type `x is T t` is `(t = x as T) is not null`. Compiled under warnings as errors and compared with the original on 20,000 random inputs, with a side-effecting `R(t)` logged: 0 failures. Made under the campaign owner's mandate, not individually reviewed. |
| 2026-10-21 | Rules 14 and 17, wording from the first agents to use them: sharing by two **or more** methods; the measured Primitive Obsession threshold (strictly more than 30 % and more than ten; `Guid` counts; struct members are not arguments); a struct parameter named after its struct; interpolated-string values stay plain; a group may change call sites in other files of the class; rule 17 leaves out an unreachable trailing `return c;`, and merges adjacent switch-expression arms with identical results. | Reports of the o4 agents: `StreamingHelpers.Params` (four and ten methods sharing a struct), `EncodingHelper.VideoEncoderParams` (bitrate values in interpolated strings, a call site in the split-off file), `LibraryManager.Views` (`Guid`), `StreamBuilder.TranscodingCases` (CS0162). The switch-expression form: `HlsCodecStringHelpers.Vp9.GetVp9ExtendedProfileString` 9.38 to 9.68; adjacent constant arms with one result match exactly the same inputs. Made under the campaign owner's mandate, not individually reviewed. |
| 2026-10-21 | Wording from the o4 server agent: `out T t` without `?` under `#nullable disable`; the Stopped flag passes `false` in; rule 16 on the inner `if` of an `else` branch; constructors appear not to count toward Primitive Obsession. | `UserViewManager` (nullable disabled), `LibraryManager.GetCollectionFolders` and `RegisterItem` (8.81 to 9.38 in three steps), `MediaSourceManager` (38 of 130 arguments is 29 %, yet flagged; 38 of 117 without the constructor is 32 %). Wording only. |
| 2026-10-21 | Recipe S body: the up-to-four-files exception written into the recipe (it was only in the change log), with "no smell other than a frozen-API one" instead of "10.00", and the measured *Overall Code Complexity* threshold. | `EncodingHelper.cs` 7.78 to 9.68 with four new files at 10.00; only the public constructor's over-injection is left. Every single-group split was FLAT; the threshold (at least seven functions, mean cc above 4.0) was measured on synthetic files through the MCP server and decided the packing. Made under the campaign owner's mandate, not individually reviewed. |
| 2026-10-22 | Recipe E rule 14 for public methods outside the plugin packages that implement no package member, are not controller actions and are not called from tests. | The campaign owner: skip only what would need plugin updates. The blocked list had treated every public signature as frozen; plugins compile against the five NuGet packages only. Four files are blocked by such methods only: `HlsCodecStringHelpers.Vp9` (`GetVp9String`), `StreamingHelpers` (`GetStreamingState`), `FileStreamResponseHelpers` (`GetTranscodedFile`), `LiveStreamHelper` (`AddMediaInfoWithProbe`). Residual risk: a plugin that references `Jellyfin.Api.dll` directly, which is not a supported surface. Made under the campaign owner's mandate, not individually reviewed. |
| 2026-10-22 | Rule 14, non-package public methods: a `#pragma` for CA1034 around the public nested struct, and XML docs where the project requires them. | The first agent to use the exception found that a public nested struct fails the build in `Jellyfin.Api` (CA1034 is an error there) and adds a warning in `Emby.Server.Implementations`. Measured on uncommitted trials: `HlsCodecStringHelpers.Vp9` 9.68 to 10.00 and `LiveStreamHelper` 9.68 to 10.00, call-site files not down. The pragma follows three existing uses in the codebase. Made under the campaign owner's mandate, not individually reviewed. |
| 2026-12-11 | Format: rules 7 and 10 to 17 of Recipe E became the recipes ET, CI, SS, CX, XL, PO, XR, EH and OR, each with *Use when*, *Not covered by*, *How*, *Only when*, *Before* and *After* from a landed commit, *Careful*, *Evidence* and *Provenance*; Recipe E keeps rules 1 to 6, 8 and 9 as its steps 1 to 8. No condition was added, dropped or relaxed: each rule's sentences moved into the new recipe, with references to other rules rewritten as recipe codes. | So that the catalogue reads in the same form as the campaign's two C counterparts and its use can be counted per recipe (the `Recipe:` trailer below). Phase-1 commits name the rules only in their subject lines, when at all. Converted by Claude Code (Claude Opus 5.5); decided by the campaign owner. |
| 2026-12-11 | Phase 2: the catalogue grows. Any agent may add a recipe or an amendment (*Growing the catalogue*); every refactor commit carries a `Recipe:` trailer. The three rules, the prohibitions and the verification loop stay the owner's. | Decided by the campaign owner, at the start of phase 2. |
| 2026-12-11 | Phase 2 scope and fast loop: the scope becomes every production C# file except tests, fuzz, the generated EF migrations and the built-in plugins under `MediaBrowser.Providers/Plugins/` (`scope.json`; the phase-1 scope is kept as `scope-audio-tracks.json`). Public and protected signatures stay frozen. *The verification loop* builds and tests the touched project per step, the solution and the integration tests per task, and the full suite once per lane batch. | Owner's decision: phase 2 compares with 3SX (whole codebase) and ImageMagick (MagickCore), and should iterate faster than the ImageMagick campaign, whose repeated mutation and performance runs slowed it. The guard and the per-step measurement are unchanged. Not run yet; the first lane batch is its test. |
| 2026-12-18 | Recipe D (amendment): copies that differ in three values may be merged into one helper of at most four parameters (the three values and one shared variable). | Blocked, independently, in the round-7 pilot: R7-010 `AudioFileProber.FetchDataFromTags` (five MusicBrainz id blocks differ in a provider and two tag-name literals; the agent expects the file to pass 8 with it) and R7-024 `LocalImageProvider` (`AddLogoImages` against `AddThumbImages`, differing in two names and an image type). Compiled under warnings as errors (a model of the three-value shape) and compared with the original on 30,000 random inputs: 0 failures. Added by the campaign owner's session on 2026-12-18 (Claude Code, Claude Sonnet 5.5); not yet measured on the real files, so its first uses are reported for review. |
| 2026-12-18 | Recipe SS (rule 8): in a `switch` statement on constant labels, any whole sections may move to the helper, not only a suffix; the helper takes the original's `default:`. | Blocked in R7-006 `BaseNfoParser.FetchDataFromXmlNode`: the leading sections (`dateadded` to `sorttitle`) were a prefix and could not move, and the remaining watched, playcount and lastplayed blocks kept Bumpy Road (7.10). For constant labels the order of the sections decides nothing, so moving a prefix equals moving a suffix of a reordered switch. Compiled under warnings as errors and compared with the original on 30,000 random inputs, with stacked labels, a `break` inside a section and an unhandled label: 0 failures. Added by the campaign owner's session on 2026-12-18 (Claude Code, Claude Sonnet 5.5); not yet measured on the real file, so its first use is reported for review. |
| 2026-12-18 | Wording from the round-7 second pass: Recipe D's context struct and merge may be one commit (D and CX trailers); a group of PO steps over several methods of one file may be one commit when the *Excess Number of Function Arguments* smell only clears after all of them (measured as a group, as rule 14 already allows for Primitive Obsession). | `AudioFileProber` (D + CX, 6.78 to 7.21), `BaseNfoSaver` (D + CX 8.81 to 9.09; PO over two methods FLAT alone, 8.81 together), `LocalImageProvider` (PO over four methods, 9.38 to 9.68, then 10.00). A struct with no user of its own would be pointless as a separate commit. Wording only, no new transformation shape. Made under the campaign owner's mandate, not individually reviewed. |
| 2026-12-18 | Recipe XF (new): extract a block that writes locals read later and returns early from the method; result struct with a `Skipped` flag, `async` when the block awaits. | R7-026 `FFProbeVideoInfo.ProbeVideo`: Bumpy Road of 2 bumps that E, EH, XR, XL and P each left FLAT (the block assigns two locals and returns on two paths, with `await`). Compiled under warnings as errors and compared with the original on 30,000 random inputs (DVD, Blu-ray and plain branches, `await`, logged side effects, an exception at a random call): 0 failures. Measured 9.24 to 9.38. Added by a task agent (Claude Code, Claude Sonnet 5.5); first use reported for review. |
| 2026-12-18 | Recipe D (amendment): copies that differ in a type and in the one method they call may merge into a generic helper that takes a `static` lambda for that call. | R7-142 `SqliteExtensions` (`TryGetBoolean`, `TryGetInt32`, `TryGetInt64`, `TryGetSingle`, `TryGetDouble`): 8.81 to 9.68 on a trial. Compared with the originals on 25,000 random database values (NULL, integers, reals, text, blobs) times the five methods, 125,000 comparisons of result, `out` value and exception type and message: 0 failures. Added by Claude Sonnet 5.5 (Claude Code task agent). |
| 2026-12-20 | Recipe OL (new): stacked constant case labels that share a body become one `case a or b:` label. | `XmlReaderExtensions.GetPersonFromXmlNode` (four sections, cc 17 to 12, 8.94 to 9.07); a scan of the server scope found 30 sections in 19 files. Compiled under warnings as errors and compared with the original on 30,000 random inputs (120,000 comparisons over string, enum, int and char switches, with side effects): 0 failures. Added by a task agent (Claude Code, Claude Sonnet 5.5); the first uses are reported for review. |
| 2026-12-20 | Recipe ETO (new): extract a block that assigns an `out` parameter and returns on every path, the helper keeping the `out` parameter's name, type and attributes. | `NetworkUtils.TryParseHost` and `TryParseToSubnet`: both `Try...` methods with bumps whose blocks Recipe ET refuses because they assign the `out` parameter. Compiled under warnings as errors and compared with the original on 30,000 random inputs (60,000 comparisons of result, `out` value, exception and effect log; a tail and a mid block with a recursive call): 0 failures. Added by a task agent (Claude Code, Claude Sonnet 5.5); the first uses are reported for review. |
| 2026-12-20 | Recipe ETO: *Only when* also admits paths that throw, and refuses a block that assigns a local read after the call site (`finally`, `using` disposal). | Independent review of the first uses (`NetworkUtils`): both gaps found in the recipe text; no commit was affected. Wording only, no change to what the recipe may move. |
| 2026-12-20 | Recipe LL (new): lift the block body of a lambda that returns on every path into a private method, called as `i => Helper(i, ...)`. | `BaseDynamicImageProvider.GetStripCollageImagePaths` (9.38 to 9.68) and `DynamicImageProvider.GetItemsWithImages` (9.16 to 9.53): the branches sat inside a `Select` lambda, which E and ET do not reach. Compiled under warnings as errors and compared with the original on 25,000 random inputs times three shapes (captured local, derived return types with `DistinctBy`, exception at a random element): 75,000 comparisons, 0 failures. Added by a task agent (Claude Code, Claude Sonnet 5.5); first uses reported for review. |
| 2026-12-20 | Recipe LL: *Only when* names the one-parameter limit, captured structs, `IQueryable`/`Expression` overloads, nullable return and the inferred element type. | Independent review of the first uses (`BaseDynamicImageProvider`, `DynamicImageProvider`): five gaps in the text, none in the commits. Wording only. |
| 2026-12-20 | Recipe OL: independent confirmation, and Recipe D: an identical lookup-and-guard prefix of blocks whose tails differ may be extracted as a Try-helper with a `[NotNullWhen(true)] out` value. | A second lane found the same OL shape independently (`EpisodeNfoParser`, `BaseItemXmlParser.Fields`; scratch project, warnings as errors, 30,000 random inputs over 4 switches, 120,000 comparisons, 0 failures); its duplicate playbook commit was dropped at merge. The D extension was used once (`ComicInfoReader.ReadStringInto`/`ReadIntInto`) and found behaviour-preserving by independent review; first use, reported for review. |
| 2026-12-20 | Recipe LB (new): move the whole body of a loop that continues on some paths into a void method, each `continue;` becoming `return;`; `async Task` when the body awaits. | `MovieSimilarItemsProvider` (`ApplyDimensionScores`, `ComputeBatchScoresAsync`) and `AudioResolver.ResolveMultipleAudio`: Recipe CI leaves a no-op `if (Helper(...)) { continue; }` for a whole body, Recipe XR only covers bodies that write locals. Compiled under warnings as errors and compared with the original on 25,000 random inputs times two models (sync with an inner loop's own `continue`; async with an exception at a random step): 50,000 comparisons, 0 failures. Added by a task agent (Claude Code, Claude Sonnet 5.5); first uses reported for review. |
| 2026-12-20 | Recipe CX, step 9: a value read inside an EF-translated lambda is copied into a local of the same name at the top of the helper, instead of being read as `context.X`. | `MovieSimilarItemsProvider.ComputeBatchScoresAsync` (a struct of the id list, the database context and the hidden-version subquery; the EF lambdas stay textually unchanged, which a unit test cannot verify, so the closure shape is kept). Wording and plumbing only: no statement changes and nothing new moves; a struct field copied into a local is the same reference. Added by a task agent (Claude Code, Claude Sonnet 5.5); first use reported for review. |
| 2026-12-20 | Recipe XF (amendment): the value form (paths that return different expressions carry them in a `Value` member, flag `Returned`, four members at most), and a loop standing wholly inside the block may keep its own `break`/`continue`. | `BaseVideoResolver.ResolveVideo`: the loop over the children writes `videoInfo` and `videoType` and returns a freshly built disc video on two paths; Recipes E, EH, XR and XF (constants only) each refused it. Compiled under warnings as errors and compared with the original on 30,000 random inputs (children lists of files and directories, three return paths, a logged resolver call, a null result): 0 failures. Added by a task agent (Claude Code, Claude Sonnet 5.5); first use reported for review. |
| 2026-12-20 | Recipe EH (amendment, step 8): a null-sentinel form for a block whose returns all build a fresh non-null object. | `BaseVideoResolver.ScanChildrenForVideo`: two `return CreateDiscVideo(...)` paths inside a loop, in a helper still at cc 9 (9.68; with the form 10.00). Compiled under warnings as errors and compared with the original on 30,000 random inputs (a loop with a guard, two returning paths, logged side effects at each call, a fall-through): 0 failures. Added by a task agent (Claude Code, Claude Sonnet 5.5); first use reported for review. |
| 2026-12-20 | Recipes LB, CX step 9, XF value form, EH step 8: wording. LB names the call-site `ConfigureAwait`, `async` limits and "outside the loop body"; CX step 9 requires the exact static type; XF's member limit reads four in the value form and `Value` is null/default only where the return type admits it; EH step 8 requires a non-virtual callee. | Independent review of the first uses (`InstallationManager`, `MovieSimilarItemsProvider`, `BaseVideoResolver`): the uses all comply; the text left gaps. Wording only. |
| 2026-12-20 | Recipe D (amendment): identical blocks that each return from the method on one path become one Try-helper with an `out` result. | `SeriesNfoSeasonProvider.GetXmlFile` (two `tvshow.nfo` lookups, season then series path): 9.53 to 9.68. Compared with the originals on 20,000 random inputs (random paths, a set of existing files, a trace of the lookups, `Exists` and `GetFile` calls: 20,000 comparisons of result and effect log), 0 failures; compiled under warnings as errors. Added by a task agent (Claude Code, Claude Sonnet 5.5); first use reported for review. |
| 2026-12-20 | Recipe XR (amendment): a local declared inside the block, assigned on every path and read after it, may be a result member in a block without a `continue` or `break` that targets an enclosing loop (a `break` of a `switch` inside the block is fine). | `SplashscreenBuilder.CreateSplashscreen` (a `switch` that picks a poster or a backdrop: the bitmap read after the block and two indexes written). Compared with the original on 20,000 random inputs (counter, indexes, a stand-in image source with a call trace: result, both indexes and trace), 0 failures; compiled under warnings as errors. Added by a task agent (Claude Code, Claude Sonnet 5.5); first use reported for review. |
| 2026-12-20 | Recipe PO (amendment): overloads whose runs differ only in the type of one parameter share one generic struct, each call site naming the type argument of the overload it bound to. | `XmlTvProgramEtag` (`AppendValue(builder, name, value)` for `string?`, `DateTime`, `DateTime?`, `bool`, `bool?`, `int?`, `float?`): 9.38 to 10.00. Compared with the originals on 20,000 random inputs (strings including null and separators, dates, nullable bools, ints and floats; 140,000 appended values compared as text), 0 failures; compiled under warnings as errors. Added by a task agent (Claude Code, Claude Sonnet 5.5); first use reported for review. |
| 2026-12-20 | Recipe D (amendment): copies that differ in one statement on a field or on `this` merge into a private instance helper taking an `Action<T>`; the lambda captures `this`. | `PluginsController.EnablePlugin`, `DisablePlugin`, `UninstallPluginByVersion`: 9.09 to 9.38. Compared with the originals on 20,000 random inputs times three actions (known and unknown ids, a throwing action; 60,000 comparisons of result, exception and effect log), 0 failures; compiled under warnings as errors. Added by a task agent (Claude Code, Claude Sonnet 5.5); first use reported for review. It builds on the existing D text (lane D's Try-helper form stays as it is). |
| 2026-12-20 | Recipe D (amendment): text for the identical lookup-and-guard prefix as a Try-helper with one or more `[NotNullWhen(true)] out` values, which may also assign a parameter of the prefix. | `UserLibraryController` (eight actions starting with the same user and item lookups and two `NotFound()` guards). Compared with the originals on 20,000 random inputs (null and empty ids, known and unknown users and items; result and effect log), 0 failures; compiled under warnings as errors. Builds on, and does not replace, lane D's row. Added by a task agent (Claude Code, Claude Sonnet 5.5); first use reported for review. |
| 2026-12-20 | Recipe EH (amendment): step 3 also admits a block whose every `return` returns the same result-building expression (`NotFound()`, `new ContentResult()`), evaluated at the call site. | `ImageController.GetImageResult` (the not-modified checks, `return new ContentResult();` twice) and `EnvironmentController.ValidatePath`. Compared with the originals on 20,000 random inputs (branch flags and counters, effect log including the evaluation of the returned expression), 0 failures; compiled under warnings as errors. Added by a task agent (Claude Code, Claude Sonnet 5.5); first use reported for review. |
| 2026-12-20 | Recipe PA (new): a chain of branches that each hold one nested `if (c) { A }` with the same action becomes a predicate returning the inner conditions, and the original runs `A` once. | `SyncPlayAccessHandler.HandleGroupRequirement`: Bumpy Road Ahead (3 bumps), 9.84 to 10.00. Compiled under warnings as errors and compared with the original on 20,000 random inputs (non-exclusive outer conditions, effect log of every evaluation and action), 0 failures. Added by a task agent (Claude Code, Claude Sonnet 5.5); first use reported for review. |
| 2026-12-20 | Recipes PA, D (Action<T> form, Try-helper prefix), XR amendment: preconditions tightened (chain is the method's tail, nested `if` has no `else`, `A` uses no condition variable, no `await` in a condition; `Action<T>` statement returns `void` and has no `await`/`ref`/`out`/mutable capture; Try-helper not `async`, `[NotNullWhen]` only where the original guarded; XR `break` rule targets an enclosing loop). | Independent review of the first uses (`SyncPlayAccessHandler`, `PluginsController`, `UserLibraryController`, `LibraryController`, `SplashscreenBuilder`): the uses all comply; the text left gaps. Wording only. |
| 2026-12-20 | Recipe LV (new): move the whole body of a loop that carries one local value into a method returning that value, each `continue;` becoming `return x;`; the call site is `x = Helper(...);`. | `M3uParser.GetChannelsAsync`: the body carries `extInf` and continues on three paths, so LB (no written local read later), CI (not the whole body, no written local read later) and XR (a struct for two or three locals) did not apply; 8.41 to 8.81. Compiled under warnings as errors and compared with the original on 25,000 random inputs times two models (sync list parser with an effect log; `async` body with `ConfigureAwait(false)` and an exception at a random call): 50,000 comparisons, 0 failures. Added by a task agent (Claude Code, Claude Sonnet 5.5); first use reported for review. |
| 2026-12-20 | Recipe LV: *Only when* refuses a `catch` or `finally` outside the loop that reads the carried value, and step 5 names the call-site `ConfigureAwait`; the XR *Not covered by* wording is repaired. | Independent review of the first use (`M3uParser.GetChannelsAsync`): the use complies; the text left gaps. Wording only. |
| 2026-12-20 | Recipe PO (amendment): an `internal` method of an assembly that is not a plugin package, not called from tests, may take a parameter object like the public non-package exception; the struct is `internal`. | `DtoExtensions.AddAdditionalDtoOptions` (`internal static`, five arguments, 27 call sites in `Jellyfin.Api` controllers, none in tests). Compiled under warnings as errors in a scratch project and compared with the original on 30,000 random inputs (null and non-null `bool?`/`int?` values, an evaluation-order log of the call-site arguments, the options object's resulting state and identity), 0 failures. Added by a task agent (Claude Code, Claude Sonnet 5.5); first use reported for review. |
| 2026-12-20 | Recipe LB, step 6 (amendment): one leading call statement of the body (`cancellationToken.ThrowIfCancellationRequested();`) may stay in the loop, the rest of the body moving. Recipe XR, step 5 (amendment): locals declared inside the block, assigned on every path, need no current value passed in. | `TrickplayManager.DiscoverExistingTrickplayAsync` (the loop body needs five parameters with the cancellation token; the interval and count block declares and assigns both locals). Compiled under warnings as errors and compared with the original on 25,000 random inputs (a cancellation at a random step, an `async` body with three `continue` paths, an interval and count chosen on two paths; result log, exception type and message, count of checks), 0 failures. Added by a task agent (Claude Code, Claude Sonnet 5.5); first uses reported for review. |
| 2026-12-20 | Recipe EA (new): extract an exit helper whose block contains `await` (`async Task<bool>`, `return;` becomes `return true;`, the call site `if (await Helper(...).ConfigureAwait(false)) { return; }`). | `TrickplayManager.RefreshTrickplayDataInternal`: the import of existing tiles returns on two paths after two awaits (8.40 to 8.46); EH forbids `await`, XF needs a written local. Compiled under warnings as errors and compared with the original on 25,000 random inputs (two return paths and a fall-through, three awaits, an exception at a random await, `try` / `finally` around the call): 0 failures. Added by a task agent (Claude Code, Claude Sonnet 5.5); first use reported for review. |
| 2026-12-20 | Recipe DX (new): merge three or more copies of a block that differ in the variable and in four or more values into one helper taking the variable and a `readonly record struct` of the values. | `ItemUpdateController.UpdateItem`: four copies (season, episode of a series, episode of a season, track) of the rating and tag propagation; Recipe D allows three differing values. Compiled under warnings as errors and compared with the original on 25,000 random trees (null and mixed-case ratings, locked fields, tags, two nesting modes, the parent mutated before its children): 0 failures. Added by a task agent (Claude Code, Claude Sonnet 5.5); first use reported for review. |
| 2026-12-20 | Recipe MN (new): `if (A) { if (B) { S } }` with no else and nothing else in the outer block becomes `if (A && B) { S }`. | `ItemUpdateController.UpdateItem` (the album-artist and artist blocks, 8.81 to 8.95): the nesting made two bumps that Recipe G cannot remove (statements follow). Compiled under warnings as errors and compared with the original on 25,000 random inputs (pattern variables, a log of every term evaluated, `||` terms parenthesised): 0 failures. Added by a task agent (Claude Code, Claude Sonnet 5.5); first use reported for review. |
| 2026-12-20 | Recipe LA (new): lift the body of an `async` lambda (any number of parameters, no returned value) into a private `async Task` method; the lambda keeps `async` and awaits the helper. | `GuideManager.PreCacheImages`: a `Parallel.ForEachAsync` callback of 42 lines; Recipe LL refuses `async` lambdas and more than one parameter (7.31 to 7.37). Compiled under warnings as errors and compared with the original on 25,000 random inputs (two returns, a `continue`, an exception at a random await, a token cancelled at the start, a service whose answer depends on the call count): 0 failures. Added by a task agent (Claude Code, Claude Sonnet 5.5); first use reported for review. |
| 2026-12-20 | Recipe EA: the fresh-object form of lane I's duplicate EA is folded into this recipe (step 7), and *Only when* refuses mixed `ConfigureAwait` values, `ref`/`out` parameters of the enclosing method, locals read in `catch`/`finally`/lambdas, and a side-effecting local initializer. Recipe LV (lane I's duplicate, 'Updates One Local') is dropped: its only use scored WORSE; the other LV stays. | Two lanes added an EA and an LV independently; independent review of both found the same gaps. The fresh-object form was used in `M3UTunerHost.GetChannelStream` and `ChannelManager.GetChannelItems` (`Recipe: EA`), judged behaviour-preserving by review. |
| 2026-12-20 | Recipe EH (amendment, step 8): the null-sentinel form also admits blocks whose every `return e;` returns a string literal or a local tested `is not null` just before. | `SvgSecurityValidator.Validate` (cc 10, the node `switch` of the reader loop returns a literal or the `reason` of a validator; 9.38 to 9.68). Compiled under warnings as errors in a scratch project and compared with the original on 25,000 random inputs (a loop of node kinds with a `when` section, stacked labels, an effect log of every call; result and log), 0 failures. Added by a task agent (Claude Code, Claude Sonnet 5.5); first use reported for review. |
| 2026-12-20 | Recipe P (amendment): the trailing terms of an `&&` chain may become a predicate when the leading terms (including a pattern variable such as `raw is long ts`) stay at the call site and the moved terms read that variable. | `MigrateLibraryDb.ReadDateTimeFromColumn` (`rawValue is long unixTimestamp && unixTimestamp > 0 && unixTimestamp <= ...`; a pattern variable of a struct type, which the existing pattern-variable form excludes; 9.68 to 10.00). Compiled under warnings as errors in a scratch project and compared with the original on 30,000 random inputs (a leading effect term, `long`, `int`, `string` and null values, an effect log of every term evaluated), 0 failures. Added by a task agent (Claude Code, Claude Sonnet 5.5); first use reported for review. |
| 2026-12-20 | Recipe DF (new): copies identical apart from one value-returning call and the assigned member merge into a generic helper that takes a `Func<TIn, T>` for the call. | `ItemsController.ApplyArtistNames` and `ApplyStudioNames` (6.64 to 7.05, the duplication group cleared). Compiled under warnings as errors and compared with the original on 25,000 random inputs (two derived result types, a service that throws at a random call and logs every call): 0 failures. Added by a task agent (Claude Code, Claude Sonnet 5.5); first use reported for review. |
| 2026-12-20 | Recipe DO (new): copies that create a state object, hand it to one shared call and make one `void` call on it merge into a generic helper that takes the object and an `Action<TState>`. | `PlayingGroupState.HandleRequest` (seven overloads; Recipe D's `Action<T>` form needs a looked-up object and one overload, 8.28 to 9.38). Compiled under warnings as errors in a scratch project and compared with the original on 30,000 random inputs (four request types with overloaded handlers, three state types, an early return, an exception at a random call; effect log and exception): 0 failures. Added by a task agent (Claude Code, Claude Sonnet 5.5); first use reported for review. |
| 2026-12-20 | Recipe TB (new): the branches of `if (c) { A } else { B }` before the final `return false;` of a Try method each become a Try helper with the same `out` parameter, and the call site is `if (c && TryA(..., out result)) { return true; }` and `if (!c && TryB(..., out result)) { return true; }`. | `NetworkManager.MatchesBindInterface`: two bumps (9.24 to 9.38); ETO needs every path to return, EH has no `out` result, MN needs no `else`. Compiled under warnings as errors in a scratch project and compared with the original on 30,000 random inputs (both values of the condition, a fall-through branch with a log, a throw after assigning `result`, a seeded `out` value): 0 failures. Added by a task agent (Claude Code, Claude Sonnet 5.5); first use reported for review. |
| 2026-12-20 | Recipe EA, step 8 (amendment): a block that is the last statement of a loop body may end some paths in `continue;` of that loop; each becomes `return false;` in the helper. | `HdHomerunManager.StartStreaming`: the target-setting block of the tuner loop returns on success and `continue`s after releasing the lock (9.09 to 9.38). Compiled under warnings as errors in a scratch project and compared with the original on 30,000 random inputs (an `async` loop with three earlier `continue` paths, an awaited release, a `finally`, an exception at a random await; result, log and a field assigned before the loop exit): 0 failures. Added by a task agent (Claude Code, Claude Sonnet 5.5); first use reported for review. |
| 2026-12-21 | Recipe EH (amendment, step 8): a value-type sentinel form for a block of a `T?` method whose every `return e;` returns a `T`. | `MigrateLinkedChildren.ResolveChildIdFromPathOrLibraryItem` (`Guid?`; the relative-path block returns `idByAbsolutePath` on one path and falls through otherwise). Compiled under warnings as errors in a scratch project and compared with the original on 30,000 random inputs (null and rooted paths, null folders, random path maps, a `\0` path that throws, an effect log; result, exception type and log), 0 failures. Added by a task agent (Claude Code, Claude Sonnet 5.5); first use reported for review. |
| 2026-12-21 | Nullable flow analysis, case 4 (amendment): a private instance predicate that null-checks fields of its own object carries `[MemberNotNullWhen(true, nameof(...))]` for exactly those fields. | `JellyfinMigrationService.RollbackMigrationAsync` (`_backupKey != default && _backupService is not null && _jellyfinDatabaseProvider is not null`, 8.15 to 8.41; the file is not `#nullable disable`). Compiled under warnings as errors in a scratch project and compared with the original on 30,000 random inputs (default and non-default tuples, null and non-null fields; result of the guarded body), 0 failures. Added by a task agent (Claude Code, Claude Sonnet 5.5); first use reported for review. |
| 2026-12-21 | Recipe TG (new): a prefix of lookups and guards that leave the method or the iteration becomes a `Try` helper with a `[NotNullWhen(true)] out` value, called as `if (!TryX(..., out var x)) { continue; }`. | `NextUpService.CollectNextPlayed` (9.63 to 9.68): the loop body cannot move whole because its candidates are an anonymous-type list; Recipe D's Try prefix needs two copies. Compiled under warnings as errors in a scratch project and compared with the original on 30,000 random inputs (missing keys, missing and null entities; an effect log): 0 failures. Added by a task agent (Claude Code, Claude Sonnet 5.5); first use reported for review. |
| 2026-12-21 | Recipe G (wording): the if/else flip with a repeated final return and renamed same-scope locals is named in the recipe. | Review of `LocalizationManager.GetSingleRatingScore` (lane T): the use was sound but the text did not cover it. Wording only. |
| 2026-12-21 | Recipe MD (new): `if (A) { var x = E; if (x is not null) { S } }` with a reference-type `E` becomes `if (A && E is { } x) { S }`, the merged variable named uniquely in the method. | `DtoService.AddParentLogoArtAndThumbImages`: three blocks of the shape, Bumpy Road Ahead (8.95 to 9.09); Recipe MN needs nothing between the two `if`s. Compiled under warnings as errors in a scratch project and compared with the original on 25,000 random inputs times two shapes (50,000 comparisons of effect log and written members), 0 failures; the scratch build showed that a pattern variable of an `if` condition leaks into the enclosing block, hence the unique names. Added by a task agent (Claude Code, Claude Sonnet 5.5); first use reported for review. |
| 2026-12-21 | Recipe S (amendment): also when CodeScene reports *Low Cohesion*; one group of unconnected members per commit. | `ImageController.Items` (6.49 after a PO step, Low Cohesion with nine by-name image actions, three item-id image actions, the user-image and splashscreen actions and the serving helpers in one file): two splits, each moving members unchanged, took it to 9.38 with Low Cohesion gone. Earlier lanes already split for this smell (`ImageController`, 4e996f63ce; `NetworkManager`) without the trigger being written down. The transformation is the one Recipe S already moves; only its trigger is new, so no random-input comparison is needed. Added by a task agent (Claude Code, Claude Opus 5.5); first use reported for review. |
| 2026-12-21 | Recipe EF (new): a block of a controller action whose paths return different `ControllerBase` result factories (`NotFound`, `Forbid`, ...) or fall through becomes a helper returning `ActionResult?`, `null` at its end, called as `var denied = Helper(...); if (denied is not null) { return denied; }`; an `if` / `else` block may be flipped inside the helper. | `PlaylistsController.RemoveItemFromPlaylist` (Bumpy Road Ahead, 2 bumps): EH step 8 refuses because the factories are virtual; no override or controller subclass exists in the repository. Compiled under warnings as errors in a scratch project of real `ControllerBase` subclasses and compared with the original on 25,000 random inputs times two shapes (result type, status code, value and effect log), 0 failures; two planted mutations were caught. Approved by the campaign owner from the lane V report. Added by a task agent (Claude Code, Claude Opus 5.5); first use reported for review. |
| 2026-12-21 | Recipe S (amendment): a split may also move a method whose smell-removing step is blocked in place only by a file-level finding the step brings or reveals (*Overall Code Complexity*, *Primitive Obsession*, *String Heavy Function Arguments*, *Low Cohesion*, *Code Duplication* with other methods of the file), when the original scores `UP` and the blocked step then scores `UP` in the new file; a split that only moves a smell is reverted. | Server-scope lane V (core packages): `SeasonPathParser.GetSeasonNumberFromPathSubstring` (E in place FLAT: *Overall Code Complexity* and *Primitive Obsession*), `MediaSourceInfo.GetDefaultAudioStream` and `MediaStream.VideoRange` (ET and E in place brought *Overall Code Complexity*), `ContainerHelper.ContainsContainer` (EH in place DOWN 9.38 to 8.81: *Code Duplication*, *Primitive Obsession*, *String Heavy Function Arguments*), `DrawingUtils.ResizeFill` (P in place WORSE: *Primitive Obsession*), `FileSystemHelper.ResolveLinkTarget` (ET FLAT: *String Heavy Function Arguments*), `Video.RefreshedOwnedItems` (E DOWN 9.84 to 8.81: *Low Cohesion*), `BaseXmlSaver.WriteDateNodesAsync` (E DOWN: *Code Duplication*), `EpisodeNfoParser.FetchDataFromXmlNode` (SS DOWN: *Overall Code Complexity*), `SubtitleDownloader.DownloadSubtitles` (ET DOWN: *Primitive Obsession*); in each, the step then scored `UP` in the new file (most to 10.00). The *Use when* named only *Number of Functions* and *Overall Code Complexity*, and the FLAT-split paragraph already counted *Primitive Obsession* and revealed *Code Duplication* as file-level smells. Wording only: what the recipe moves (members, unchanged, nothing widened) and how it is checked (`--together`) do not change, so no random-input comparison applies. Added by a lane agent (Claude Code, Claude Opus 5.5); first uses reported for review. |
| 2026-12-21 | Recipe HC (new): the collection expression of a `foreach` / `await foreach` header moves into a `var` local declared directly before the loop. | `MoveExtractedFiles.PerformAsync`: the Complex Conditional sits in the Entity Framework lambdas of the `await foreach` header, which Recipe P cannot move (9.24 to 9.68). Compiled under warnings as errors in a scratch project and compared with the original on 25,000 random inputs times three shapes (75,000 comparisons of effect log, result and exception; a capturing progress callback, a struct enumerable, cancellation and random exceptions): 0 failures; a deliberately wrong variant failed. Added by a task agent (Claude Code, Claude Opus 5.5); first use reported for review. |
| 2026-12-21 | Recipe HC, *Only when* (amendment, narrowing): the collection expression must produce a new value (a call or query chain, an object creation, or a reference-type expression); never a struct-typed variable or `ref`-returning access, never an inline array; *Careful* says the recipe moves the operators out of the loop header and does not lower the method's complexity. | Independent review of the first use (`MoveExtractedFiles.PerformAsync`, a call chain, unaffected): hoisting a struct variable makes the loop iterate a copy, which for an inline array silently redirects `foreach (ref ...)` writes; the original evidence covered struct values only. Narrows the recipe, so no new comparison is needed. Added by the coordinating agent (Claude Code, Claude Opus 5.5). |
| 2026-12-21 | Recipe EF step 3 and *Only when*, Recipe S step 3, *Nullable flow analysis* scope (wording): EF's step 3 also rules out a factory hidden with `new` or overloaded in an intermediate base class unless every return there is a `new`; *Only when* says "local or parameter"; the nullable rules (no `!`) name EF; a new partial file of a split carries no class-level attribute. | Independent review of the first uses (`PlaylistsController.RemoveItemFromPlaylist`, and the controller splits of lane V): all sound; the gaps were in the text only. `BaseJellyfinApiController` declares `Ok<T>` overloads that return `new`. Wording only. Added by the coordinating agent (Claude Code, Claude Opus 5.5). |
