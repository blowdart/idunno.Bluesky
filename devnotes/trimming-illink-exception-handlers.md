# ILLink can delete `catch` handlers in trimmed code

## Summary

The IL trimmer (ILLink) in .NET 9.0.x, and in .NET 10.0.x releases that predate its fix, can remove a
`catch` (or `finally`) clause that is still reachable. Code that can only be reached through the
removed handler is deleted too. A trimmed application then fails with an exception that the source
code plainly catches, and any checks that followed the handler never run.

* Upstream issue: [dotnet/runtime#131088](https://github.com/dotnet/runtime/issues/131088)
* Fix: [dotnet/runtime#131236](https://github.com/dotnet/runtime/pull/131236)
* release/10.0 backport: [dotnet/runtime#132980](https://github.com/dotnet/runtime/pull/132980)
* No release/9.0 backport was found. Assume every net9.0 trim is affected.

At the time of writing, the repository's net9.0 trims use ILLink 9.0.23 and its net10.0 trims use
ILLink 10.0.15. Both versions have the bug.

## Mechanism

When ILLink folds a constant in a method, it removes the code that the constant makes unreachable.
The constant can be a feature switch such as `JsonSerializer.IsReflectionEnabledByDefault` or
`RuntimeFeature.IsDynamicCodeSupported`, or a value from interprocedural constant propagation.
`UnreachableBlocksOptimizer.GetReachableInstructionsMap` marks reachable instructions, then checks
each exception handler **once**:

* If any instruction in a handler's `try` range is already marked reachable, it marks the handler
  body reachable and continues.
* Otherwise, it records the handler as unreachable. `BodySweeper.CleanExceptionHandlers` later
  removes it.

A `try` block can be reachable only after control leaves an *earlier* handler. When that earlier
handler is scanned after the later `try`, the later `try` is still unmarked when it is checked, so its
handler is removed. The fixed trimmer repeats the scan until no new handler bodies become reachable.

The bug therefore needs both of the following:

1. The method contains a constant that ILLink folds. Without one, ILLink does not rewrite the method
   body.
2. A `try` block is reachable only through a previous `catch` or `finally`. The usual shape is two
   consecutive expected-exception checks:

   ```csharp
   try
   {
       Parse(badInput);
       throw new InvalidOperationException("Expected a JsonException.");
   }
   catch (JsonException)
   {
   }

   // Reachable only by leaving the catch above, because the try always throws.
   try
   {
       Serialize(invalidValue);
       throw new InvalidOperationException("Expected a JsonException.");
   }
   catch (JsonException)        // ILLink removes this clause...
   {
   }

   MoreChecks();                // ...and this code, which is reachable only through it.
   ```

## How this affected the repository

`trimming/PublicApiSmoke/Program.cs` contained exactly this shape, and its top-level program also
checks `JsonSerializer.IsReflectionEnabledByDefault`. On both net9.0 and net10.0, the trimmed smoke
crashed with an unhandled `JsonException: Null is not permitted.`. The trimmed assembly no longer had
the catch clause around the second check, and the property and reference round-trip checks after it
had been removed.

The smoke now routes every expected-exception check through `ExpectJsonException`. Each `try` then
sits at the start of its own small method, where it is always reachable.

The library assemblies were checked with every package rooted
(`trimming/PackageAnalysis`, net9.0 and net10.0) and showed no affected handlers. Some handlers
disappear legitimately and are not this bug:

* `TolerantPolymorphicConverter.SnapshotResolver` loses its `finally` when
  `IsReflectionEnabledByDefault` is `false`. The whole reflection-only branch that owns the
  `finally` is genuinely dead.
* When an application does not root a library, methods it never calls are replaced by ILLink's small
  throwing stub (the `unreachablebodies` optimization). Their exception handlers disappear with the
  original body.

## Rules for code that is trimmed

These rules apply to library code and to the trimming smoke projects.

* Do not write a `try` that can only be reached by leaving another `catch` or `finally`. This matters
  most in methods that test a feature switch or another trimmer-folded constant.
* Put expected-exception checks in a helper method that contains the `try`, as the smoke's
  `ExpectJsonException` does, rather than writing them inline one after another.
* Do not try to work around the bug with `--disable-opt ipconstprop` or
  `--disable-opt unreachablebodies`. Feature-switch substitution still rewrites the method body, so
  those switches do not prevent it.
* After ILLink in every supported SDK contains the fix, this note and the restriction can be
  retired. Until then, keep the helper pattern.

## Detecting the problem

The bug produces no trimming warning. To check a build, compare the number of exception-handling
regions per method in the untrimmed and trimmed copies of an assembly:

1. Build the untrimmed assemblies, for example
   `dotnet build <project> -c Release -f <tfm> -o <original-dir>`.
2. Publish a trimmed copy:
   `dotnet publish <project> -c Release -f <tfm> -r win-x64 --self-contained true -o <trimmed-dir> -p:PublishTrimmed=true`.
   Use `trimming/PackageAnalysis` to root every package.
3. For each assembly, use `System.Reflection.Metadata` (`PEReader.GetMethodBody(...).ExceptionRegions`)
   to count the exception regions of each method in both copies, keyed by declaring type, method name
   and signature. Report methods whose count fell.
4. For each reported method, disassemble both bodies. If the trimmed body is a short throwing stub,
   or the removed handler belongs to code that a folded constant really makes dead, the removal is
   correct. If the handler protects code that can still run, you have found this bug. Restructure the
   method as described above.

The trimming smoke (`trimTest.ps1`) also catches regressions in code that it exercises. A removed
handler there surfaces as an unhandled exception, because each expected-exception check throws if
its handler is skipped.
