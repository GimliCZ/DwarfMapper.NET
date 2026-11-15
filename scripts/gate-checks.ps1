#!/usr/bin/env pwsh
# ─────────────────────────────────────────────────────────────────────────────────────────────────────
# DwarfMapper gate-band checks — the R2 "mandatory raise" half of the ratchet invariant
# (Issues/round22/RESEARCH-97-PERCENT-GATES.md §3), dot-sourced by scripts/housekeeping.ps1.
#
# The repo has always had the floor half of the ratchet: a measured value below the floor fails. R2 adds
# the FORCING half: a measured value a full quantum ABOVE the floor also fails, with a message that says
# to raise the floor to the measured value in the same commit. Improvement becomes irreversible by
# construction — slack cannot be banked, and every kill-list round mechanically drags the floor behind it.
#
# THE QUANTUM IS ONE UNIT OF THE GATE'S OWN PRECISION (R1: floors equal the measured value truncated to
# the gate's stated precision): 1.0 pp for the one-decimal coverage floors, 1 point for the integer
# Stryker `break` values. The research's Q5 default names "one mutant's score-worth" for a mutation leg;
# an integer `break` cannot express a sub-point raise, so the enforceable quantum is 1 point — at the
# current populations (201 / 284 / 113 scoreable) a single Killed mutant already crosses the next integer
# from each leg's measured score, so the two formulations coincide today. Deviation from the literal Q5
# wording stated here deliberately; the maintainer's Q5 answer supersedes it.
#
# These live in their own file, with no top-level execution, so the band logic is unit-testable: the
# SelfValidation suite (GateBandLogicTests) dot-sources this file alone and drives every function through
# fake inputs in both failure directions. Do not add script-level statements here.
#
# R4 note: every check in this file reads a DETERMINISTIC oracle — line-coverage counts and mutant-status
# counts. Branch percentages and wall-clocks stay informational (no gate on a nondeterministic oracle).
# ─────────────────────────────────────────────────────────────────────────────────────────────────────

# The one R2 raise message, verbatim in both gates; RatchetInvariantScanTests pins the phrase.
$script:RaiseFloorMessage = 'raise the floor to the measured value in this commit'

# ─────────────────────────────────────────────────────────────────────────────────────────────────────
# Coverage: returns $null when the measured line coverage sits inside [floor, floor + 1.0), a failure
# STRING otherwise (the caller accumulates across assemblies, matching the housekeeping loop's style).
# Comparison in integer tenths so binary-float representations of one-decimal values cannot flip a band
# edge (78.3 stores as 78.2999…; multiplying and rounding first makes the arithmetic exact).
# ─────────────────────────────────────────────────────────────────────────────────────────────────────
function Test-CoverageWithinBand {
    param(
        [Parameter(Mandatory)][string]$AssemblyName,
        [Parameter(Mandatory)][double]$Measured,
        [Parameter(Mandatory)][double]$Floor
    )
    $measuredTenths = [long][math]::Floor([math]::Round($Measured * 10, 6))  # truncate: the floors' own rule
    $floorTenths = [long][math]::Round($Floor * 10)
    $shownMeasured = $measuredTenths / 10.0

    if ($measuredTenths -lt $floorTenths) {
        return "coverage: $AssemblyName line coverage $shownMeasured% fell below the measured floor $Floor%"
    }
    if ($measuredTenths -ge ($floorTenths + 10)) {
        return ("coverage: $AssemblyName line coverage $shownMeasured% is >= 1.0 pp above the floor $Floor% - " +
                "the floor no longer equals the measurement (invariant R2): $script:RaiseFloorMessage " +
                "(scripts/housekeeping.ps1 `$coverageFloors, with the re-measurement's date in its comment).")
    }
    return $null
}

# ─────────────────────────────────────────────────────────────────────────────────────────────────────
# Mutation: recomputes the leg's RAW score from the JSON report's status strings (same out-of-process
# regex idiom as Assert-MutantsWereTested — the report embeds every mutated file's source, so a full
# ConvertFrom-Json buys nothing). detected = Killed + Timeout, scoreable = Killed + Survived + Timeout +
# NoCoverage; Ignored never enters (ruling (b): the only Ignored population is the H7 progress guard).
# Throws below `break` (Stryker's own exit code fails first in a real run — this makes the check provable
# against a fake report, and catches a leg whose exit code lied) and throws on floor(score) >= break + 1
# with the R2 raise message. Passes inside the band.
# ─────────────────────────────────────────────────────────────────────────────────────────────────────
# ─────────────────────────────────────────────────────────────────────────────────────────────────────
# The per-leg adjudication out of Issues/ledgers/equivalent-mutants.md: how many mutants are PROVEN
# equivalent, the ceiling that follows from them, and how many kills the leg is known to report without
# any test performing them. Returns $null for a leg the ledger does not carry, so a new leg gates on the
# band alone until someone adjudicates it.
# ─────────────────────────────────────────────────────────────────────────────────────────────────────
function Get-LegAdjudication {
    param([Parameter(Mandatory)][string]$Leg)

    $path = Join-Path $PSScriptRoot '..' 'Issues' 'ledgers' 'equivalent-mutants.md'
    if (-not (Test-Path -LiteralPath $path)) { return $null }

    $text = Get-Content -Raw -LiteralPath $path
    # The ledger is prose around ONE fenced json block; take the first fence rather than the whole file.
    $fence = [regex]::Match($text, '(?s)```json\s*(\{.*?\})\s*```')
    if (-not $fence.Success) { return $null }

    # A json block that does not parse reads as no ledger, so every leg gates on the band alone, as a leg the
    # ledger has never adjudicated does. That cannot pass a regression, because the break check in
    # Assert-MutationScoreWithinBand does not read the ledger. It can turn a leg with recorded phantom kills into a
    # "raise the floor" failure, which is loud and names the leg; the fix is then the ledger's json, not the floor.
    try { $doc = $fence.Groups[1].Value | ConvertFrom-Json } catch { return $null }
    # The leg key is the config's own name for it; 'doc tooling' and 'code fixes' carry a space in the
    # housekeeping switch but not in the ledger, which keys them as one word.
    $key = $Leg -replace ' ', ''
    $legs = $doc.legs
    if ($null -eq $legs -or -not ($legs.PSObject.Properties.Name -contains $key)) { return $null }
    $row = $legs.$key

    $phantom = 0
    if ($row.PSObject.Properties.Name -contains 'reportedPhantomKills') { $phantom = [int]$row.reportedPhantomKills }

    return [pscustomobject]@{
        ProvenEquivalent     = [int]$row.provenEquivalent
        RawCeiling           = [double]$row.rawCeiling
        ReportedPhantomKills = $phantom
    }
}

# ─────────────────────────────────────────────────────────────────────────────────────────────────────
# The THIRD way a leg lies (after an empty population and an unrunnable config): Stryker counts a Timeout
# as DETECTED, so a starved machine reports a perfect score. Three local runs did exactly that - the
# pipeline leg twice on 2026-09-27 (263 and 266 of 284 mutants Timeout, "100.00 %") and the runtime leg on
# 2026-10-11 (151 of 159) - each while the host was reaping processes for memory. A hand-planted "timed out"
# mutant from the first of them was killed by one failing test in a normal 1 m 21 s run: the timeouts were
# the machine, not the mutants.
#
# The share is measured, not guessed. Over the 40 local reports on record, every genuine run is at or below
# 4.5 % Timeout (5 of 110 - the 110-mutant leg's mutants that genuinely do not terminate); the three void
# runs are 92-94 %. 25 % sits five times above the first and far below the second.
# ─────────────────────────────────────────────────────────────────────────────────────────────────────
$script:MaxTimeoutShare = 0.25

function Assert-NotTimeoutDominated {
    param(
        [Parameter(Mandatory)][string]$Leg,
        [Parameter(Mandatory)][string]$ReportPath
    )
    $raw = Get-Content -Raw -LiteralPath $ReportPath
    $timeout = ([regex]::Matches($raw, '"status"\s*:\s*"Timeout"')).Count
    $scoreable = ([regex]::Matches($raw, '"status"\s*:\s*"(Killed|Survived|Timeout|NoCoverage)"')).Count
    if ($scoreable -gt 0 -and $timeout / $scoreable -gt $script:MaxTimeoutShare) {
        throw ("mutation ($Leg): $timeout of $scoreable scoreable mutants TIMED OUT ($([math]::Round(100.0 * $timeout / $scoreable, 1)) %, " +
               "limit $([int](100 * $script:MaxTimeoutShare)) %). Stryker counts a timeout as detected, so this score " +
               "measures the machine, not the tests - a starved host (memory pressure, a parallel build) times " +
               "every mutant out. Re-run on a quiet machine; if one mutant genuinely does not terminate, it is " +
               "one, not most.")
    }
}

function Assert-MutationScoreWithinBand {
    param(
        [Parameter(Mandatory)][string]$Leg,
        [Parameter(Mandatory)][string]$ReportPath,
        [Parameter(Mandatory)][int]$Break
    )
    if (-not (Test-Path -LiteralPath $ReportPath)) {
        throw "mutation ($Leg): no report at $ReportPath - the R2 band check has nothing to measure"
    }
    # Before the band: a timeout-dominated score is void, and a void score must not be band-checked - its
    # "raise the floor" demand would ask for the number the machine invented.
    Assert-NotTimeoutDominated -Leg $Leg -ReportPath $ReportPath
    $raw = Get-Content -Raw -LiteralPath $ReportPath
    $killed = ([regex]::Matches($raw, '"status"\s*:\s*"Killed"')).Count
    $timeout = ([regex]::Matches($raw, '"status"\s*:\s*"Timeout"')).Count
    $survived = ([regex]::Matches($raw, '"status"\s*:\s*"Survived"')).Count
    $noCoverage = ([regex]::Matches($raw, '"status"\s*:\s*"NoCoverage"')).Count
    $scoreable = $killed + $timeout + $survived + $noCoverage
    if ($scoreable -eq 0) {
        # Assert-MutantsWereTested owns the vacuity diagnosis; this is only the divide-by-zero guard.
        throw "mutation ($Leg): 0 scoreable mutants in $ReportPath - vacuous run, no score to band-check"
    }
    $detected = $killed + $timeout
    $score = $detected / $scoreable * 100
    $scoreFloored = [int][math]::Floor([math]::Round($score, 6))
    $shown = [math]::Round($score, 2)

    # ── The proven ceiling as an INSTRUMENT ──────────────────────────────────────────────────────────
    # A measured score ABOVE the leg's proven ceiling is arithmetically impossible: the ceiling is
    # (scoreable - provenEquivalent) / scoreable, so exceeding it means a mutant the ledger proved
    # unkillable was reported killed. On 2026-09-23 the generator leg did exactly that - 97.11 % against a
    # 96.62 % ceiling - and the two extra "kills" were Stryker's static-mutant attribution, not tests:
    # both were planted permanently in src/ and the whole solution stayed green. Without this branch the
    # band check below reads the same run as "raise the floor to 97", which would gate the leg on accidental
    # kills and turn the next honest run into a reported REGRESSION that never happened.
    # The ceiling is recomputed HERE, from this report's own denominator and the ledger's proven count,
    # rather than read from the ledger's `rawCeiling`. That field is TRUNCATED to two decimals while $score
    # is not, so comparing the two reports an excess that is pure storage artifact: the runtime leg's
    # 123/126 is 97.619048 % against a stored ceiling of 97.61, and the two are the same number. Measured
    # across all six legs at the commit that fixes this, runtime was the one that tripped it.
    $legData = Get-LegAdjudication -Leg $Leg
    $exactCeiling = if ($null -ne $legData) { ($scoreable - $legData.ProvenEquivalent) / $scoreable * 100 } else { 0 }
    if ($null -ne $legData -and $score -gt ($exactCeiling + 0.0005)) {
        $expectedSurvivors = $legData.ProvenEquivalent - $legData.ReportedPhantomKills
        if ($survived -ne $expectedSurvivors) {
            throw ("mutation ($Leg): RAW score $shown% ($detected/$scoreable) is ABOVE the proven ceiling " +
                   "$([math]::Round($exactCeiling, 2))%, and $survived mutant(s) survived where the ledger expects " +
                   "$expectedSurvivors ($($legData.ProvenEquivalent) proven-equivalent less " +
                   "$($legData.ReportedPhantomKills) recorded phantom kill(s)). Either an equivalence proof is " +
                   "WRONG or the phantom count is stale. Do NOT raise the floor on this run: PLANT the mutant " +
                   "in src/ and run the whole solution first - a report that says Killed is not evidence a test " +
                   "kills it, because Stryker runs a `"static`": true mutant against every test and counts any " +
                   "failure as its kill.")
        }

        Write-Host ("   ${Leg}: RAW $shown% exceeds the proven ceiling $([math]::Round($exactCeiling, 2))% by the " +
                    "$($legData.ReportedPhantomKills) recorded static-mutant phantom kill(s); $survived " +
                    "survivor(s) match the ledger, so the CEILING is banded against instead of the report.") -ForegroundColor DarkYellow
        $score = $exactCeiling
        $scoreFloored = [int][math]::Floor([math]::Round($score, 6))
        $shown = "$([math]::Round($exactCeiling, 2)) (capped at the proven ceiling; the report said $shown)"
    }

    if ($score -lt $Break) {
        throw ("mutation ($Leg): RAW score $shown% ($detected/$scoreable) is below break $Break - " +
               "regression (check the Timeout bucket first: a Timeout counts as detected, so a " +
               "re-classification moves the score with no test having changed).")
    }
    if ($scoreFloored -ge ($Break + 1)) {
        throw ("mutation ($Leg): RAW score $shown% ($detected/$scoreable) floors to $scoreFloored, a full " +
               "point above break $Break - the floor no longer equals the measurement (invariant R2): " +
               "$script:RaiseFloorMessage (break AND low together - Stryker 4.16 refuses low < break with " +
               "exit 0 - citing this run in the config's comment).")
    }
    Write-Host "   ${Leg}: RAW score $shown% ($detected/$scoreable) within [$Break, $($Break + 1)) - floor equals measurement" -ForegroundColor DarkGray
}

# ─────────────────────────────────────────────────────────────────────────────────────────────────────
# Newest mutation-report.json written since $Since, or $null. Mirrors the lookup inside
# Assert-MutantsWereTested (scripts/housekeeping.ps1) — kept separate so that function's contract, which
# three config comments cite by name, stays untouched.
# ─────────────────────────────────────────────────────────────────────────────────────────────────────
function Find-LatestMutationReport {
    param(
        [Parameter(Mandatory)][string]$Root,
        [Parameter(Mandatory)][datetime]$Since
    )
    return Get-ChildItem -Path $Root -Recurse -Filter 'mutation-report.json' -ErrorAction SilentlyContinue |
           Where-Object { $_.LastWriteTime -ge $Since } |
           Sort-Object LastWriteTime -Descending | Select-Object -First 1
}

# ─────────────────────────────────────────────────────────────────────────────────────────────────────
# The composition housekeeping's three mutation legs call: locate this run's report, read the config's
# `break`, band-check the raw score. Separate from the core assert so the core stays drivable by a fake
# report in the unit battery.
# ─────────────────────────────────────────────────────────────────────────────────────────────────────
function Assert-LegScoreWithinBand {
    param(
        [Parameter(Mandatory)][string]$Leg,
        [Parameter(Mandatory)][string]$StrykerOutputRoot,
        [Parameter(Mandatory)][string]$ConfigPath,
        [Parameter(Mandatory)][datetime]$Since
    )
    $report = Find-LatestMutationReport -Root $StrykerOutputRoot -Since $Since
    if (-not $report) {
        throw "mutation ($Leg): no mutation-report.json since $Since - the R2 band check has nothing to measure"
    }
    $configBreak = (Get-Content -Raw -LiteralPath $ConfigPath | ConvertFrom-Json).'stryker-config'.thresholds.break
    Assert-MutationScoreWithinBand -Leg $Leg -ReportPath $report.FullName -Break ([int]$configBreak)
}

# ─────────────────────────────────────────────────────────────────────────────────────────────────────
# I4 — the DECONTAMINATION sweep, widened from "the leg's own target DLL" to every product assembly in
# every test bin.
#
# Stryker has no test sandbox and backs up only the files it OVERWRITES. The analyzer-referencing test
# projects reference DwarfMapper.Generator with ReferenceOutputAssembly="false", so their bins hold no
# pre-run copy of it — Stryker plants a MUTATED DwarfMapper.Generator.dll there during the mutate/compile
# phase, no `*.stryker-unchanged` marker is written beside it, restore never touches it, and
# RepoWriteGuard's leftover-backup signal structurally cannot fire. P5 found six such bins after a run
# that was otherwise clean (ConsumerTests/CleanCorpus, ConsumerTests/Host, CorpusTests, DifferentialTests,
# IntegrationTests, Testing.Tests). The hazard is not the leftover file: it is the NEXT incremental build,
# which keeps the newer mutant, after which those suites exercise a mutated generator and go silently
# green.
#
# `git diff --exit-code` cannot see this (bin/ is git-ignored) and neither can the leg's score. So the
# sweep is a content scan: the reference set of product assembly NAMES comes from what src/ actually
# builds, and every file of one of those names under tests/**/bin must not carry Stryker's marker.
#
# WHY THIS AND NOT RepoWriteGuard (the in-task ruling, recorded with its alternative): RepoWriteGuard is a
# WRITE-time guard inside the test process — it can refuse a write the tests themselves perform, which is
# how H1's doc-overwrite was closed. It is structurally the wrong instrument here: Stryker plants these
# DLLs from OUTSIDE any test process, before the tests run, so there is no write for the guard to
# intercept. The sweep belongs where the other post-leg proofs live (Assert-MutantsWereTested,
# Assert-LegScoreWithinBand) — after the leg, reading the tree. T3-H1 NOTE 3 is that precedent.
#
# It FAILS rather than deletes, deliberately: silently deleting the evidence would turn a Stryker
# behaviour change into a no-op and leave the next reader with nothing to read. The message names every
# offending file and the remedy.
#
# R4/H7 clean: the oracle is file CONTENT, never a timestamp and never a clock. P5's original detection
# used "timestamped inside the run's mutate/compile phase", which is exactly the wall-clock oracle H7
# forbids — a slow run, a clock skew or a re-run would both miss mutants and invent them.
# ─────────────────────────────────────────────────────────────────────────────────────────────────────
# ─────────────────────────────────────────────────────────────────────────────────────────────────────
# Remove-PlantedMutants — the "Delete the listed files and rebuild" remedy that
# Assert-NoMutatedProductBinaries prescribes, performed instead of merely instructed.
#
# WHY THIS EXISTS. Stryker backs up only the files it OVERWRITES. A test project that references the
# generator as an ANALYZER (ReferenceOutputAssembly=false, no CopyLocal) gets a mutant planted with no
# *.stryker-unchanged beside it, so Stryker's own restore cannot put it back. Every local
# `housekeeping.ps1 -Mutation` therefore ends with mutated product assemblies under tests/**/bin, and the
# assertion fires EVERY time. CI never noticed because each nightly leg runs in a throwaway container.
#
# WHY THE ASSERTION STAYS, AND IS NOT MADE VACUOUS BY THIS. This function deletes; the assertion that
# follows still has to pass on its own terms. It fails if anything mutated SURVIVES the delete - a locked
# file, a copy outside tests/**/bin, or a mutant carrying a backup that restore should have handled and
# did not. What changes is that the expected, well-understood residue no longer stops the run; what does
# not change is that an unexpected mutated binary still fails the gate loudly.
#
# The deleted files are BUILD OUTPUT of an analyzer-only reference; the next build restores them. Nothing
# in src/ or tests/ source is touched. Every removal is printed, because a silent cleanup is how a real
# contamination would hide.
function Remove-PlantedMutants {
    param(
        [Parameter(Mandatory)][string]$Leg,
        [Parameter(Mandatory)][string]$Root
    )
    $marker = 'Stryker'
    $binSegment = [System.IO.Path]::DirectorySeparatorChar + 'bin' + [System.IO.Path]::DirectorySeparatorChar
    $srcBin = Join-Path $Root 'src'
    $productNames = [System.Collections.Generic.HashSet[string]]::new(
        [string[]]@(Get-ChildItem -Path $srcBin -Recurse -File -Filter 'DwarfMapper*.dll' -ErrorAction SilentlyContinue |
                    Where-Object { $_.FullName.Contains($binSegment, [System.StringComparison]::Ordinal) } |
                    ForEach-Object { $_.Name }),
        [System.StringComparer]::OrdinalIgnoreCase)

    $removed = 0
    Get-ChildItem -Path (Join-Path $Root 'tests') -Recurse -File -Filter 'DwarfMapper*.dll' -ErrorAction SilentlyContinue |
        Where-Object { $_.FullName.Contains($binSegment, [System.StringComparison]::Ordinal) -and
                       $productNames.Contains($_.Name) } |
        ForEach-Object {
            $bytes = [System.IO.File]::ReadAllBytes($_.FullName)
            $text = [System.Text.Encoding]::ASCII.GetString($bytes)
            if ($text.Contains($marker)) {
                Write-Host "   ${Leg}: removing planted mutant $($_.FullName)" -ForegroundColor DarkGray
                Remove-Item -LiteralPath $_.FullName -Force
                $removed++
            }
        }
    if ($removed -gt 0) {
        Write-Host ("   ${Leg}: removed $removed planted mutant(s) (analyzer-only references Stryker " +
                    "cannot restore); the next build restores them") -ForegroundColor DarkGray
    }
}

# ─────────────────────────────────────────────────────────────────────────────────────────────────────
# Blit ratio gate (round 25 T4). Reads the SAME smoke report the allocation gate reads and checks that
# each blit emission still beats its scalar twin.
#
# This is a STRUCTURAL check wearing a stopwatch. It does not measure performance and does not assert any
# absolute time - which is what keeps it honest against the house rule that smoke TIMINGS are non-gates.
# It answers one question: is the fast path still being emitted? A blit that stopped being emitted
# collapses its pair to roughly 1.0x. Nothing else in the suite would catch that, because the mapping
# stays CORRECT either way - which is exactly what makes a performance regression silent.
#
# A separate function so it can be driven against a doctored report without paying for a ~7-minute run.
# ─────────────────────────────────────────────────────────────────────────────────────────────────────
function Assert-BlitRatiosHold {
    param(
        [Parameter(Mandatory)][string]$ReportPath,
        [Parameter(Mandatory)][string]$BaselinePath
    )
    if (-not (Test-Path $ReportPath)) {
        throw "blit ratio: no JSON report at $ReportPath - the run produced no parseable results"
    }
    $baseline = Get-Content -Raw -LiteralPath $BaselinePath | ConvertFrom-Json
    $report = Get-Content -Raw -LiteralPath $ReportPath | ConvertFrom-Json
    $failures = @()

    $mean = @{}
    foreach ($b in @($report.Benchmarks)) {
        if ($null -ne $b.Statistics) { $mean[$b.Method] = [double]$b.Statistics.Mean }
    }

    foreach ($pair in @($baseline.pairs.PSObject.Properties)) {
        $fast = $pair.Value.fast
        $scalar = $pair.Value.scalar
        # Vacuity guard: a renamed or deleted scenario must FAIL the gate, never fall silently out of it.
        if (-not $mean.ContainsKey($fast)) {
            $failures += "blit ratio: '$($pair.Name)' fast arm '$fast' is missing from the report - the gate cannot see it"
            continue
        }
        if (-not $mean.ContainsKey($scalar)) {
            $failures += "blit ratio: '$($pair.Name)' scalar arm '$scalar' is missing from the report - the gate cannot see it"
            continue
        }
        if ($mean[$fast] -le 0) {
            $failures += "blit ratio: '$fast' reported a non-positive mean - it crashed or was skipped"
            continue
        }
        $ratio = $mean[$scalar] / $mean[$fast]
        if ($ratio -lt $baseline.minRatio) {
            $failures += ("blit ratio: $($pair.Name) is {0:F2}x, floor is {1:F2}x. The blit is no longer " -f $ratio, $baseline.minRatio) +
                          "beating its scalar twin, which usually means the fast path stopped being EMITTED " +
                          "for this shape - check the proof gate before assuming the machine is noisy."
        }
        else {
            Write-Host ("   {0}: {1:F2}x (floor {2:F2}x)" -f $pair.Name, $ratio, $baseline.minRatio) -ForegroundColor DarkGray
        }
    }

    if ($failures.Count) { throw ($failures -join "`n") }
    Write-Host "   blit ratio gate: every pinned pair still beats its scalar twin" -ForegroundColor Green
}

# -----------------------------------------------------------------------------------------------------
# The net10 REFERENCE PACK the ILVerify stage verifies against - the contract surface the compiler resolved
# against - wherever this machine's SDK keeps it (round 35).
#   Looked for under every dotnet root that can be named: DOTNET_ROOT, the folder of the `dotnet` on PATH, the
# folder that `dotnet` is a LINK to, Program Files on Windows; then in the NuGet package cache, NUGET_PACKAGES
# first. Both layouts share '<version>/ref/net10.0'. Newest 10.x by [version], not by text (which ranks 10.0.9
# above 10.0.11), with a prerelease suffix stripped before the cast.
#   The link is the round-35 fix. Microsoft's SDK container and a distribution's packaged SDK put a symlink on
# PATH (/usr/bin/dotnet -> /usr/share/dotnet/dotnet) and set no DOTNET_ROOT, so the stage looked in /usr/bin/packs
# and failed before verifying anything. A hosted runner sets DOTNET_ROOT, which is why CI never showed it.
# RefPackLookupTests drives this over real folders; -ResolveLink is its seam for the link.
# -----------------------------------------------------------------------------------------------------
function Get-Net10RefPack {
    param(
        [string[]]$DotnetRoots = @(),
        [string]$DotnetCommand,
        [string]$NuGetPackages,
        [Parameter(Mandatory)][string]$UserProfile,
        [scriptblock]$ResolveLink = {
            param($path)
            $target = [System.IO.File]::ResolveLinkTarget($path, $true)
            if ($target) { $target.FullName } else { $path }
        }
    )
    $roots = @($DotnetRoots | Where-Object { $_ })
    if ($DotnetCommand) {
        $roots += Split-Path -Parent $DotnetCommand
        $resolved = $DotnetCommand
        try { $resolved = [string](& $ResolveLink $DotnetCommand) } catch { $null = $_ }
        if ($resolved -and $resolved -ne $DotnetCommand) { $roots += Split-Path -Parent $resolved }
    }
    $packRoots = @($roots | Select-Object -Unique | ForEach-Object { Join-Path $_ 'packs/Microsoft.NETCore.App.Ref' })
    if ($NuGetPackages) { $packRoots += Join-Path $NuGetPackages 'microsoft.netcore.app.ref' }
    $packRoots += Join-Path $UserProfile '.nuget/packages/microsoft.netcore.app.ref'
    $refPack = $packRoots | Where-Object { Test-Path $_ } |
               ForEach-Object { Get-ChildItem $_ -Directory } |
               Where-Object { $_.Name -like '10.*' } |
               Sort-Object { [version]($_.Name -replace '-.*$', '') } -Descending |
               Select-Object -First 1
    if (-not $refPack) { throw "ilverify: no net10 ref pack found (searched: $($packRoots -join '; '))" }
    return $refPack
}

# -----------------------------------------------------------------------------------------------------
# A leg compiles only what it mutates (round 34). Stryker 4.16 mutates and compiles EVERY source of the project
# under test, whatever the config's `mutate` globs say, and drops what they exclude only afterwards: on the
# generator leg it created 16,314 mutants, rolled back 3,808 compile errors over 28 compile passes and threw
# 12,004 away as "Removed by mutate filter" - 2 min 20 s of the four-CPU run (EquatableArray trace leg,
# 2026-10-31). A source whose first token follows an <auto-generated> comment is never mutated at all: Stryker
# compiles it and neither mutates nor reports it (CsharpProjectComponentsBuilder.cs:102-119 and
# GeneratedCodeFilterExtension.IsGenerated, tag dotnet-stryker@4.16.0). So before the leg runs, every source no
# glob names gets that comment, plus '#nullable enable' - a generated file otherwise loses the project's nullable
# context. Measured in the four-CPU container on the generator leg's four globs: mutate and compile 2:20 -> 0:17,
# with the four files' mutants, their 127 compile errors and the 83 block-already-covered drops unchanged; the
# focused EquatableArray and BlittableProof runs matched the full leg's statuses mutant for mutant (span,
# mutator, replacement). The same mutants meet the same tests; only mutants no leg ever tests are no longer built.
#   Two kinds of source stay unmarked. Anything a glob names - and every glob must name a source, or this throws:
# a vacuous glob would otherwise pass the leg on nothing. And a source declaring a DiagnosticDescriptor member or
# creating one: the release-tracking analyzer reads descriptors only from hand-written code, so marking
# DiagnosticDescriptors.cs failed the build with RS2002 for every DWARF rule (2026-10-31).
#   It edits tracked sources, so it refuses a working tree: it runs in CI's throwaway checkout, or with
# -Disposable in a clone made for the purpose.
# -----------------------------------------------------------------------------------------------------
$script:UnmutatedSourceMarker = "// <auto-generated/> outside this mutation leg's globs, so Stryker compiles it without mutating it (Set-UnmutatedSourcesGenerated)"

function Set-UnmutatedSourcesGenerated {
    param(
        [Parameter(Mandatory)][string]$ConfigFile,
        [string]$Root = (Get-Location).Path,
        [switch]$Disposable
    )
    if ($env:GITHUB_ACTIONS -ne 'true' -and -not $Disposable) {
        throw ("Set-UnmutatedSourcesGenerated edits tracked sources, so it runs only in CI's throwaway checkout or, with " +
               "-Disposable, in a clone made for one leg - never in a working tree.")
    }
    $config = (Get-Content -Raw -LiteralPath (Join-Path $Root $ConfigFile) | ConvertFrom-Json).'stryker-config'
    $projectFiles = @(Get-ChildItem -LiteralPath (Join-Path $Root 'src') -Recurse -File -Filter $config.project)
    if ($projectFiles.Count -ne 1) {
        throw "${ConfigFile}: $($projectFiles.Count) files under src/ are named $($config.project); expected exactly one."
    }
    $projectDir = $projectFiles[0].DirectoryName
    # Stryker's globs are project-relative; '**/' is any depth, '*' and '?' stay inside one segment, and a {a..b}
    # span narrows lines, not files - a file a span names is in scope.
    $globs = @($config.mutate | Where-Object { $_ -and -not $_.StartsWith('!') } | ForEach-Object { $_ -replace '\{\d+\.\.\d+\}', '' })
    if ($globs.Count -eq 0) { return 0 }
    $patterns = @($globs | ForEach-Object {
        '^' + (([regex]::Escape($_) -replace '\\\*\\\*/', '(?:.*/)?') -replace '\\\*\\\*', '.*' -replace '\\\*', '[^/]*' -replace '\\\?', '[^/]') + '$'
    })

    $sources = [System.Collections.Generic.List[string]]::new()
    Get-ChildItem -LiteralPath $projectDir -Recurse -File -Filter '*.cs' |
        Where-Object { $_.FullName.Substring($projectDir.Length) -notmatch '[\\/](bin|obj)[\\/]' } |
        ForEach-Object { $sources.Add($_.FullName) }
    # ...and what the project links in from outside its folder (<Compile Include="..\Shared\DwarfLimits.cs"/>).
    $projectXml = Get-Content -Raw -LiteralPath $projectFiles[0].FullName
    foreach ($link in [regex]::Matches($projectXml, '<Compile\s+Include="(?<path>\.\.[^"]+\.cs)"')) {
        # MSBuild writes '..\Shared\X.cs'; on CI's Linux runner a backslash is a file-name character, not a separator.
        $sources.Add([System.IO.Path]::GetFullPath((Join-Path $projectDir ($link.Groups['path'].Value -replace '\\', '/'))))
    }

    # Pass 1 decides, pass 2 writes: a vacuous glob refuses the leg before any source is touched.
    $outside = [System.Collections.Generic.List[string]]::new()
    $named = @{}
    foreach ($source in $sources) {
        $relative = [System.IO.Path]::GetRelativePath($projectDir, $source) -replace '\\', '/'
        $hits = @($patterns | Where-Object { $relative -match $_ })
        foreach ($hit in $hits) { $named[$hit] = $true }
        if ($hits.Count -eq 0) { $outside.Add($source) }
    }
    $vacuous = @(for ($i = 0; $i -lt $globs.Count; $i++) { if (-not $named[$patterns[$i]]) { $globs[$i] } })
    if ($vacuous.Count) {
        throw "${ConfigFile}: the mutate glob(s) $($vacuous -join ', ') name no source of $($config.project) - the leg would test nothing."
    }

    $marked = 0
    foreach ($source in $outside) {
        $bytes = [System.IO.File]::ReadAllBytes($source)
        $bom = $bytes.Length -ge 3 -and $bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB -and $bytes[2] -eq 0xBF
        $text = [System.Text.UTF8Encoding]::new($false).GetString($bytes, $(if ($bom) { 3 } else { 0 }), $bytes.Length - $(if ($bom) { 3 } else { 0 }))
        if ($text.Contains($script:UnmutatedSourceMarker)) { continue }
        if ($text -match '\bDiagnosticDescriptor\s+\w+\s*(=|=>|\{|;)|\bnew\s+DiagnosticDescriptor\s*\(') { continue }
        $newline = if ($text.Contains("`r`n")) { "`r`n" } else { "`n" }
        $header = $script:UnmutatedSourceMarker + $newline + '#nullable enable' + $newline
        $firstLineEnd = $text.IndexOf("`n")
        $text = if ($text.StartsWith('//') -and $firstLineEnd -ge 0) {
            $text.Substring(0, $firstLineEnd + 1) + $header + $text.Substring($firstLineEnd + 1)
        } else {
            $header + $text
        }
        [System.IO.File]::WriteAllText($source, $text, [System.Text.UTF8Encoding]::new($bom))
        $marked++
    }
    Write-Host "   ${ConfigFile}: $marked of $($sources.Count) sources marked generated; $($globs.Count) glob(s) left in scope"
    return $marked
}

# -----------------------------------------------------------------------------------------------------
# A bad project-order draw is rerolled (round 34). Stryker 4.16 hands VsTest the test projects of every run - the
# coverage run and each mutant run - in one order per invocation: the enumeration order of a ConcurrentBag its
# parallel project analysis fills (InputFileResolver.AnalyzeAllNeededProjects, MaxDegreeOfParallelism = concurrency;
# tag dotnet-stryker@4.16.0). No option sets it, and the solution file cannot steer it: four debug logs of one tree
# began their analysis with four different pairs of projects. On the generator project, the draw that puts
# DwarfMapper.CompilerTests ahead of DwarfMapper.Generator.Tests makes every mutant Generator.Tests kills pay
# CompilerTests' covering run first (median 60 s a run): mutant phase 48:29 against 20:55 on the same code with the
# same statuses (the r6 and r5 full legs, four CPUs); 3 of 12 full generator legs drew it. Splitting CompilerTests'
# sampled facts so fewer of them cover such a mutant was measured first and rejected: nearly every slice of each
# population reaches the same mutants (-4 % of that cost at four parts, -7 % at ten).
#   The draw shows before anything is mutated: Stryker first discovers the test projects one at a time in that order
# (InitialisationProcess.DiscoverTests), then runs them once unmutated in it, and every one of those sessions is a
# test host whose command line names its project (the r6 leg's process trace: nine discovery hosts, then nine
# initial-run hosts, both in the order its mutant runs later used). So this launches Stryker unchanged - output
# inherited, nothing redirected - follows the two projects' test hosts, and on the bad draw kills the process tree and
# launches again; the last of -MaxAttempts launches keeps whatever it draws. Checked against real launches on four
# CPUs (rig/reroll-probe.ps1, 2026-11-01): five of five verdicts right, decided 61-81 s in, nothing left running two
# seconds after a kill, and the bad draw came up in three of the five. What a leg tests does not change - the same
# tests meet the same mutants - only the order its sessions visit the projects.
#   Whatever it cannot read keeps the run - no host seen, a lister that throws - so its worst case is the plain launch
# it replaced, never a lost leg. And it kills only what is safe to kill: a launch still discovering or running the
# unmutated suite. One already on its mutants is kept whatever its draw (-MutationBegan), because Stryker has by then
# moved the original assembly out of the test bins.
# -----------------------------------------------------------------------------------------------------
function Get-TestHostProject {
    param(
        [string]$CommandLine,
        [Parameter(Mandatory)][string[]]$Projects
    )
    # Which of the projects this process is a test host for, by its exact runtimeconfig, deps or assembly name: never
    # another process, and never a project whose name only begins with one of these.
    if ($CommandLine -notmatch 'testhost') { return $null }
    foreach ($project in $Projects) {
        if ($CommandLine -match ('[\\/]' + [regex]::Escape($project) + '\.(runtimeconfig\.json|deps\.json|dll)\b')) { return $project }
    }
    return $null
}

function Get-ProjectOrderVerdict {
    param(
        # This launch's test hosts of the two projects in the order first seen, each with Project and Seconds - how long
        # it has been seen alive so far.
        [object[]]$Hosts,
        [Parameter(Mandatory)][string]$CostlyProject,
        [Parameter(Mandatory)][string]$KillerProject,
        [double]$LongSeconds = 10
    )
    $hosts = @($Hosts | Where-Object { $null -ne $_ })
    if ($hosts.Count -eq 0) { return $null }
    # Discovery hosts are brief - CompilerTests' showed in a single 0.25 s sample of the r6 trace - but Generator.Tests'
    # lives about four seconds and cannot slip between polls, so a costly host seen before any killer host is the bad
    # draw for certain.
    if ($hosts[0].Project -eq $CostlyProject) { return 'reroll' }
    # Otherwise the costly project's discovery host may have come and gone unseen. The initial run's sessions follow
    # the same order and are long (34 s and 152 s in that trace) where no discovery host reaches LongSeconds, so the
    # first host to reach it decides.
    $long = @($hosts | Where-Object { $_.Seconds -ge $LongSeconds }) | Select-Object -First 1
    if ($null -eq $long) { return $null }
    if ($long.Project -eq $CostlyProject) { return 'reroll' }
    if ($long.Project -eq $KillerProject) { return 'keep' }
    return $null
}

function Invoke-StrykerRerollingBadOrder {
    param(
        [Parameter(Mandatory)][string]$ConfigFile,
        [string]$CostlyProject = 'DwarfMapper.CompilerTests',
        [string]$KillerProject = 'DwarfMapper.Generator.Tests',
        [ValidateRange(1, 10)][int]$MaxAttempts = 3,
        # Seams for ProjectOrderRerollTests: what to launch, and how to list live processes (objects with Id and
        # CommandLine). On Linux a test host runs as `dotnet exec ... testhost.dll`, on Windows as testhost.exe.
        [string[]]$Command = @('dotnet', 'stryker'),
        [scriptblock]$ListProcesses = {
            Get-Process -Name 'dotnet', 'testhost' -ErrorAction SilentlyContinue |
                ForEach-Object { [pscustomobject]@{ Id = $_.Id; CommandLine = $_.CommandLine } }
        },
        [ValidateRange(10, 5000)][int]$PollMilliseconds = 200,
        [ValidateRange(0.1, 600)][double]$LongSeconds = 10,
        # Whether the launch has started on its mutants. When Stryker's initial test run is over it MOVES each test
        # bin's copy of the project under test to <name>.stryker-unchanged (MutationTestProcess.Initialize ->
        # TestProjectsInfo.BackupOriginalAssembly, tag dotnet-stryker@4.16.0) and writes the mutated assembly in its
        # place a moment later. Asked once, before a kill.
        [scriptblock]$MutationBegan = {
            [bool](Get-ChildItem -Path (Join-Path (Get-Location).Path 'tests') -Recurse -File -Filter '*.stryker-unchanged' -ErrorAction SilentlyContinue |
                Select-Object -First 1)
        }
    )
    # The flag every launch site passes (MutationLaunchContractTests): a red initial test run stops the leg.
    $arguments = @($Command | Select-Object -Skip 1) + @('--config-file', $ConfigFile, '--break-on-initial-test-failure')
    # Start-Process joins its arguments with spaces and quotes nothing.
    $arguments = @($arguments | ForEach-Object { if ($_ -match '\s') { '"' + $_ + '"' } else { $_ } })
    # One record for all launches: a process alive before the first one, or a host of an earlier one, is never this
    # launch's test host - a killed launch's hosts can outlive the kill by a moment, and judging the next draw by them
    # rerolled it unseen (the battery's stale-host case).
    $prior = @{}
    try { foreach ($p in @(& $ListProcesses)) { $prior[[string]$p.Id] = $true } } catch { $null = $_ }
    for ($attempt = 1; $attempt -le $MaxAttempts; $attempt++) {
        $proc = Start-Process -FilePath $Command[0] -ArgumentList $arguments -NoNewWindow -PassThru
        $null = $proc.Handle  # held, or Windows reports no ExitCode once the process is gone
        $clock = [System.Diagnostics.Stopwatch]::StartNew()
        $hosts = [ordered]@{}  # string keys: an OrderedDictionary reads an int index as a position, not a key
        $verdict = $null
        while ($null -eq $verdict -and -not $proc.HasExited) {
            Start-Sleep -Milliseconds $PollMilliseconds
            try {
                $alive = @(& $ListProcesses)
            } catch {
                Write-Host "   attempt ${attempt}: cannot list processes ($($_.Exception.Message))"
                $verdict = 'unreadable'
                break
            }
            $now = $clock.Elapsed.TotalSeconds
            foreach ($p in $alive) {
                $key = [string]$p.Id
                if ($prior.ContainsKey($key)) { continue }
                if ($hosts.Contains($key)) { $hosts[$key].Last = $now; continue }
                $project = Get-TestHostProject -CommandLine ([string]$p.CommandLine) -Projects $CostlyProject, $KillerProject
                if ($project) { $hosts[$key] = [pscustomobject]@{ Project = $project; First = $now; Last = $now } }
            }
            $verdict = Get-ProjectOrderVerdict -CostlyProject $CostlyProject -KillerProject $KillerProject -LongSeconds $LongSeconds `
                -Hosts @($hosts.Values | ForEach-Object { [pscustomobject]@{ Project = $_.Project; Seconds = $_.Last - $_.First } })
        }
        foreach ($key in @($hosts.Keys)) { $prior[$key] = $true }
        if ($verdict -eq 'reroll' -and $attempt -lt $MaxAttempts) {
            # A kill is safe only while Stryker is still discovering or running the unmutated suite, which is where
            # both legs' verdicts come (the initial run's sessions are the long hosts). One that is already on its
            # mutants has moved the original assembly out of the test bins: killed there, it leaves them without it
            # or with a mutated copy. If the answer cannot be had, it is taken as yes.
            $mutating = $true
            try { $mutating = [bool](& $MutationBegan) } catch { Write-Host "   (cannot tell whether mutation began: $($_.Exception.Message))" }
            if ($mutating) { $verdict = 'late' }
        }
        if ($verdict -eq 'reroll' -and $attempt -lt $MaxAttempts) {
            Write-Host "   attempt $attempt of ${MaxAttempts}: $CostlyProject's test host started ahead of $KillerProject's - killing Stryker and drawing again"
            try { $proc.Kill($true) } catch { Write-Host "   (kill: $($_.Exception.Message))" }
            $proc.WaitForExit()
            continue
        }
        $outcome = switch ($verdict) {
            'keep'   { "$KillerProject's test host started first - keeping this draw" }
            'reroll' { "$CostlyProject's test host started first again - out of attempts, keeping this draw" }
            'late'   { "$CostlyProject's test host ran first, but this launch is already on its mutants - too late to reroll, keeping this draw" }
            default  { 'no verdict - keeping this draw' }
        }
        Write-Host "   attempt $attempt of ${MaxAttempts}: $outcome"
        $proc.WaitForExit()
        return $proc.ExitCode
    }
}


# -----------------------------------------------------------------------------------------------------
# Stryker launcher — correct reporters for the context, and a HARD FUSE so a leg can never hang forever.
#
# THE HANG, DIAGNOSED 2026-08-24. All three stryker-config*.json files request the `progress` reporter,
# which draws a live console progress bar using ANSI cursor control. Run interactively that is fine, and six
# runs on 2026-08-23 completed normally. Run from a DETACHED process with redirected stdout there is no
# console to address: Stryker created its output directory and then blocked forever, consuming 0.1 s of CPU
# across 17 processes in 12 seconds. Two attempts hung identically, and disabling MSBuild node reuse made no
# difference -- it was never the build.
#
# So: choose the reporter from the context. Redirected output gets the non-interactive reporters, which emit
# plain lines and need no cursor. The config files keep `progress` for the interactive case.
#
# AND a fuse regardless of cause. A gate that can hang indefinitely is worse than one that fails: a failure
# is information, a hang is a machine occupied all night with nothing to show. If the deadline passes the
# process tree is killed and the leg reports WHY, including what to try next.
# -----------------------------------------------------------------------------------------------------
function Invoke-StrykerLeg {
    param(
        [Parameter(Mandatory)][string]$Leg,
        [string]$ConfigFile,
        [int]$TimeoutMinutes = 30
    )

    $stArgs = @()
    if ($ConfigFile) { $stArgs += @('--config-file', $ConfigFile) }

    # --- msbuild-path: without it NO leg runs on a machine that has VS Build Tools -------------------
    # Stryker asks Buildalyzer for an MSBuild and gets the VS 2022 Build Tools one, which predates .NET 10
    # and cannot resolve its SDK: every project fails with MSB4236 ('the specified SDK Microsoft.NET.Sdk
    # could not be found') before a single mutant is created. `dotnet build` is unaffected, which is why the
    # rest of this repository builds happily while all four legs are dead.
    #
    # Pointed at the SDK's own MSBuild, Stryker shells out to `dotnet build` instead and the build succeeds.
    # Guarded on existence rather than hardcoded: on a runner with no VS Build Tools, Stryker already picks
    # the right one and there is nothing to correct.
    $sdkMsBuild = Join-Path (Split-Path -Parent (Get-Command dotnet).Source) `
                            'sdk' | Join-Path -ChildPath (& dotnet --version).Trim() |
                  Join-Path -ChildPath 'MSBuild.dll'
    if (Test-Path $sdkMsBuild) {
        # QUOTED. Start-Process joins -ArgumentList with spaces and quotes nothing, so the default install
        # path splits at 'Program Files' and Stryker rejects the tail as an unknown command -- a one-second
        # failure that looks nothing like a path problem.
        $stArgs += @('--msbuild-path', ('"' + $sdkMsBuild + '"'))
    }

    # --- configuration: Release, and NOT only for speed ---------------------------------------------
    # Stryker defaults to Debug. Two reasons this leg does not:
    #
    #   * An IDE holds the Debug output. Rider loads this repository's own generator as an analyzer, which
    #     locks src/DwarfMapper.Generator/bin/Debug/.../DwarfMapper.Generator.dll; Stryker's build then dies
    #     with MSB3021 ('cannot copy ... because it is being used by another process'). Every other build in
    #     this repository is Release, which is why nobody noticed. A gate that only runs when the maintainer
    #     closes their editor is a gate that does not run.
    #   * Release is what everything else here certifies -- CI, the golden manifest, every dotnet test in
    #     these scripts. Mutating a Debug build to grade a Release-validated suite is a mismatch.
    #
    # Behaviourally identical, and that was checked rather than assumed: src/ contains no '#if DEBUG', no
    # Debug.Assert, and no configuration-conditional DefineConstants, so no leg's score can move because of
    # this. If any of those three ever appear, this line stops being free.
    $stArgs += @('--configuration', 'Release')

    # --- break-on-initial-test-failure: a red suite measures nothing --------------------------------
    # A test failing BEFORE mutation is not one lost test. Stryker 4.16 then gives every static mutant an
    # explicit list of every other test instead of "every test", sends it to VsTest run after run, and the leg
    # bloats: measured 2026-10-26, Stryker itself held 6.8-8.2 GB against ~1.1 GB - the likeliest cause of the
    # CI legs dying on 16 GB runners for weeks (ci.yml, the ilverify step). With the flag the leg stops after
    # its initial run and prints the failing tests by name. CI's Stryker step passes it too;
    # MutationLaunchContractTests holds both.
    $stArgs += @('--break-on-initial-test-failure')

    # --- concurrency: DELIBERATELY NOT SET, and this comment is the correction ----------------------
    # This launcher briefly raised concurrency to cores-2, on the theory that Stryker's default of half the
    # logical processors was leaving the machine idle. MEASURED, and wrong: the generator leg, whose recorded
    # time is 21 minutes at the default, then blew through its 30-minute fuse without finishing.
    #
    # The default is not conservatism, it is the right answer. Stryker's workers are xunit processes that
    # parallelise INTERNALLY, so the two settings multiply and the PRODUCT is what lands on the CPU. Raising
    # Stryker's half over-subscribes harder, and both visible symptoms get worse: wall-clock, and mutants
    # classified Timeout that are not slow at all -- noise that reads as a detection.
    #
    # So nothing is passed and the tool's own default stands. Anyone tempted again should measure the
    # generator leg first; it has enough static mutants to make the difference obvious.

    # [Console]::IsOutputRedirected is the honest test: it is false in a terminal and true under a pipe,
    # a file redirect, or a detached task -- exactly the cases where `progress` has nothing to draw on.
    if ([Console]::IsOutputRedirected) {
        Write-Host "   non-interactive stdout detected - using 'dots' instead of the 'progress' reporter" -ForegroundColor DarkGray
        $stArgs += @('--reporter', 'dots', '--reporter', 'html', '--reporter', 'json')
    }

    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    # Start-Process rather than a bare call so the fuse has something to kill: a plain invocation gives back
    # no handle, and a fuse that cannot kill what it timed out on is decoration.
    #
    # Stdin is an EMPTY FILE, not 'NUL'. -RedirectStandardInput resolves its argument as a PATH, so 'NUL'
    # becomes <repo>/NUL, which does not exist, and Start-Process throws before anything launches -- the fuse
    # then fires on a null handle and blames the timeout for a launch failure. An empty file is the portable
    # equivalent, and it closes the other way to wait forever: a console prompt nobody is there to answer.
    $stdin = Join-Path ([System.IO.Path]::GetTempPath()) 'dwarf-stryker-stdin.txt'
    Set-Content -LiteralPath $stdin -Value '' -NoNewline
    $proc = Start-Process -FilePath 'dotnet' -ArgumentList (@('stryker') + $stArgs) `
        -NoNewWindow -PassThru -RedirectStandardInput $stdin

    if (-not $proc.WaitForExit($TimeoutMinutes * 60 * 1000)) {
        try { taskkill /PID $proc.Id /T /F 2>&1 | Out-Null } catch { }
        throw ("mutation leg '$Leg' HUNG - killed after $TimeoutMinutes min (no exit, no score).`n" +
               "  This is the round-26 hang: the 'progress' reporter needs a console and blocks without one.`n" +
               "  The launcher already swaps it out when stdout is redirected, so if you are seeing this the`n" +
               "  cause is something else - run the leg interactively to see where it stops:`n" +
               "    dotnet stryker" + $(if ($ConfigFile) { " --config-file $ConfigFile" } else { "" }))
    }

    $sw.Stop()
    Write-Host ("   leg '$Leg' finished in {0:mm\:ss}" -f $sw.Elapsed) -ForegroundColor DarkGray
    return $proc.ExitCode
}

function Assert-NoMutatedProductBinaries {
    param(
        [Parameter(Mandatory)][string]$Leg,
        [Parameter(Mandatory)][string]$Root
    )
    $marker = 'Stryker'

    # Latin1 is byte-preserving, so this is a byte scan written as a string search: metadata strings in a
    # managed assembly are UTF-8 in the #Strings heap, and Stryker's injected MutantControl names land
    # there verbatim. Never Get-Content's default decoding, which would mangle bytes it cannot decode.
    $carriesMarker = {
        param([string]$Path)
        [System.Text.Encoding]::Latin1.GetString([System.IO.File]::ReadAllBytes($Path)).Contains(
            $marker, [System.StringComparison]::Ordinal)
    }

    $binSegment = [System.IO.Path]::DirectorySeparatorChar + 'bin' + [System.IO.Path]::DirectorySeparatorChar

    # 1. The reference set: the assemblies src/ actually produces. Taking the names from the tree rather
    #    than hard-coding them means a new product project is swept the day it first builds.
    $originals = @(Get-ChildItem -Path (Join-Path $Root 'src') -Recurse -File -Filter 'DwarfMapper*.dll' `
                                 -ErrorAction SilentlyContinue |
                   Where-Object { $_.FullName.Contains($binSegment, [System.StringComparison]::Ordinal) })
    if ($originals.Count -eq 0) {
        throw ("decontamination ($Leg): no product assembly found under src/**/bin - the sweep has no " +
               "reference set and would pass by looking at nothing. Build the solution before the leg.")
    }

    # 2. The scanner's own premise, checked rather than assumed (the Assert-MutantsWereTested lesson): if a
    #    clean src build already carries the marker it stops discriminating, and every later green is
    #    meaningless. Note this is also why the scan is restricted to PRODUCT assembly names - the test
    #    assemblies legitimately contain the literal "Stryker" in their own source and always match.
    $dirtyOriginals = @($originals | Where-Object { & $carriesMarker $_.FullName })
    if ($dirtyOriginals.Count -gt 0) {
        throw ("decontamination ($Leg): the src-built ORIGINALS already match '$marker' (" +
               (($dirtyOriginals | ForEach-Object { $_.FullName }) -join ', ') + "). The marker no longer " +
               "discriminates a mutant from a clean build, so this sweep cannot prove anything - either " +
               "src/ is itself contaminated (rebuild it) or the marker needs replacing.")
    }

    $productNames = [System.Collections.Generic.HashSet[string]]::new(
        [string[]]@($originals | ForEach-Object { $_.Name }), [System.StringComparer]::OrdinalIgnoreCase)

    # 3. Every copy of one of those assemblies anywhere under tests/**/bin - not just beside a
    #    *.stryker-unchanged backup, which is precisely the set Stryker never wrote a backup for.
    $planted = @(Get-ChildItem -Path (Join-Path $Root 'tests') -Recurse -File -Filter 'DwarfMapper*.dll' `
                               -ErrorAction SilentlyContinue |
                 Where-Object { $_.FullName.Contains($binSegment, [System.StringComparison]::Ordinal) -and
                                $productNames.Contains($_.Name) })
    if ($planted.Count -eq 0) {
        throw ("decontamination ($Leg): not one product assembly was found under tests/**/bin. The test " +
               "projects reference the product, so an empty scan means the layout moved and the sweep is " +
               "looking at nothing - a vacuous pass, which is the failure mode this check exists to deny.")
    }

    $offenders = @($planted | Where-Object { & $carriesMarker $_.FullName })
    if ($offenders.Count -gt 0) {
        throw ("decontamination ($Leg): " + $offenders.Count + " MUTATED product assembly/assemblies " +
               "survived the leg under tests/**/bin:" + [Environment]::NewLine +
               (($offenders | ForEach-Object { '  ' + $_.FullName }) -join [Environment]::NewLine) +
               [Environment]::NewLine +
               "Stryker backs up only files it OVERWRITES, so an analyzer-only reference (no CopyLocal, no " +
               "pre-run copy) gets a mutant planted with NO *.stryker-unchanged marker and restore never " +
               "touches it. The next incremental build keeps the newer mutant and those suites then " +
               "exercise a mutated product, silently green. Delete the listed files and rebuild.")
    }

    Write-Host "   ${Leg}: $($planted.Count) product assemblies under tests/**/bin, none mutated" -ForegroundColor DarkGray
}

# ─────────────────────────────────────────────────────────────────────────────────────────────────────
# Invoke-DecontaminatedMutationLeg — runs one mutation leg so that its planted mutants are removed on EVERY
# exit, and refuses to start a leg on a tree that is already contaminated.
#
# WHY (round 30, measured twice in one day). Each leg used to end with Remove-PlantedMutants and
# Assert-NoMutatedProductBinaries as its LAST two statements, after Assert-LegScoreWithinBand. So:
#   * a leg that beat its floor by a full point THREW at the R2 band check - as it must - and never reached
#     the sweep, leaving six mutated DwarfMapper.Generator.dll copies in tests/**/bin/Release;
#   * a leg killed from outside (the harness stopped one for low memory) never reached it either, and the NEXT
#     leg measured on the contaminated tree and reported a score that described a mutated product.
# The finally closes the first. The pre-flight closes the second, which no finally can: a killed process runs
# nothing, so the only place to catch its leftovers is the start of the next leg.
#
# The body's own failure is re-thrown after decontamination, so an R2 or below-break red still fails the run
# with its own message. If the post-leg sweep ALSO fails, both are reported - neither hides the other.
function Invoke-DecontaminatedMutationLeg {
    param(
        [Parameter(Mandatory)][string]$Leg,
        [Parameter(Mandatory)][string]$Root,
        [Parameter(Mandatory)][scriptblock]$Body
    )

    Assert-NoMutatedProductBinaries -Leg "$Leg (pre-flight)" -Root $Root

    $failure = $null
    try {
        & $Body
    }
    catch {
        $failure = $_
    }
    finally {
        # In a finally so a stopped pipeline (Ctrl+C, a -TimeoutMinutes kill) still removes what was planted.
        Remove-PlantedMutants -Leg $Leg -Root $Root
    }

    try {
        Assert-NoMutatedProductBinaries -Leg $Leg -Root $Root
    }
    catch {
        if ($failure) {
            throw ("mutation leg '$Leg' failed: $($failure.Exception.Message)" + [Environment]::NewLine +
                   "and its decontamination sweep ALSO failed: $($_.Exception.Message)")
        }
        throw
    }

    if ($failure) {
        throw $failure
    }
}

# ─────────────────────────────────────────────────────────────────────────────────────────────────────
# Package-size ceiling (round-23 S6; the RESEARCH-97-PERCENT-GATES "package/binary size ratchet" row).
#
# The shipped .nupkg has a MEASURED ceiling in whole KB, and the ceiling equals the measurement truncated
# (invariant R1: the gate's stated precision is the KB, and no cushion is added on top). A package over
# its ceiling fails; the only fix is a commit that re-measures and moves the number WITH the reason,
# exactly as $coverageFloors and allocation-baseline.json are moved.
#
# WHY A SIZE GATE AT ALL, given ApiCompat and PublicAPI.Shipped/Unshipped already guard the SURFACE:
# because a surface check cannot see what is not surface. An accidentally embedded resource, a dependency
# that started shipping into lib/, a second copy of an analyzer - all of those leave the public API
# identical and the package fatter. Size is the cheap secondary signal for exactly that class.
#
# DELIBERATELY ONE-SIDED, unlike the R2 coverage/mutation band and unlike the two-directional allocation
# pins. A package that SHRINKS is not a finding the way a smaller allocation is: allocated bytes are a
# behavioural fact whose unexplained movement means the code changed, while package size has no
# correctness meaning at all. The round-23 plan's S6 row says "raise-only-with-re-measure" and this
# follows it. If the maintainer later wants the forcing direction too, the band shape is one line away -
# Test-CoverageWithinBand above is the template.
#
# NOTE THE TIGHTNESS, so nobody is surprised by the first red: at the measured 247 KB the headroom to the
# ceiling is ~530 bytes. That is what "the ceiling equals the measurement at the gate's stated precision"
# costs, and it is the same bargain the one-decimal coverage floors and the exact allocation pins make.
# Any generator or runtime change that adds half a kilobyte of IL is expected to re-measure this number
# in its own commit; the failure message says so.
#
# R4 clean: the oracle is a file's length in bytes. No clock, no percentage, no sampling.
#
# MEASURED 2026-08-22, Windows, SDK 10.0.101, at commit 81c4ace (the round-23 branch tip when S4 and S6
# were written), CI=true, from a `git clean -xdf` tree, two independent packs each:
#   DwarfMapper.1.0.2-rc.1.nupkg          253,420 B and 253,421 B  -> floor(253421/1024) = 247 KB
#   DwarfMapper.Testing.1.0.2-rc.1.nupkg   48,508 B and  48,508 B  -> floor( 48508/1024) =  47 KB
# (The one-byte wobble is NuGet's random .psmdcp part name, not build output - scripts/repro-pack-check.py
# measured exactly that and its header records it.)
#
# RE-MEASURED 2026-09-02 (round-28 audit), Windows, SDK 10.0.101, Release, -p:EnablePackageValidation=false
# (the nightly job's own pack line), working tree of the round-27/28 diff:
#   DwarfMapper.1.0.2-rc.1.nupkg          287,189 B  -> floor(287189/1024) = 280 KB   (was 247)
#   DwarfMapper.Testing.1.0.2-rc.1.nupkg   48,769 B  -> floor( 48769/1024) =  47 KB   (unchanged)
# The main package outgrew its ceiling during rounds 24-27 and no commit re-measured it, so the nightly
# `package-size` job has been red since then: the gate did its job, and nobody read the nightly. Where the
# ~33 KB went (bytes raw / deflated, 1.0.2-rc.1 at e9d2a77 -> the rc5 pack of this tree):
#   DwarfMapper.Generator.dll   517,120 / 168,960 -> 576,512 / 189,348   the rounds' pipeline growth
#   DwarfMapper.xml             153,769 /  34,693 -> 168,571 /  38,638   doc comments on the new surface
#   DwarfMapper.dll              40,960 /  17,333 ->  42,496 /  18,082
#   README.md                    73,456 /  24,921 ->  74,062 /  25,089
#   DwarfMapper.CodeFixes.dll    24,576 unchanged
# The gate itself runs on ubuntu-24.04 (ci.yml package-size job), so the same tree was also packed in a
# mcr.microsoft.com/dotnet/sdk:10.0.101 container with CI=true and a locked restore, the job's exact recipe:
#   DwarfMapper.1.0.2-rc.1.nupkg          286,985 B  -> 280 KB   (Windows 287,189: the 204-byte delta is
#   DwarfMapper.Testing.1.0.2-rc.1.nupkg   48,715 B  ->  47 KB    CRLF vs LF in DwarfMapper.xml and the
#   nuspec, plus 10-20 bytes of deflate variance per DLL; every DLL is byte-identical raw on both.)
# Both environments truncate to the same KB; the ceiling is the number the gate will actually measure.
#
# AND AGAIN THE SAME DAY, after the round-28 fixes for the consumer-reported emission warnings (nullable-element
# collections and dictionary values, constructor-argument and projection null-forgiving, the [MapTo] registry's
# collection helper annotations, [Obsolete] enum members: ~1.7 KB of generator IL in all):
#   Windows  DwarfMapper.1.0.2-rc.1.nupkg  288,884 B -> 282 KB      Testing 48,772 B -> 47 KB
#   ubuntu   DwarfMapper.1.0.2-rc.1.nupkg  288,676 B -> 281 KB      Testing 48,732 B -> 47 KB   (the gate's own)
# The two platforms now STRADDLE the KB boundary (the 208-byte CRLF/LF difference in the XML doc and nuspec).
# The ceiling is the larger measurement, 282: it is a measurement (Windows), and the same tree must be green
# wherever the gate is run - 281 would leave 92 bytes on ubuntu and be red on every Windows pack. Headroom to
# the first red byte (289,792): 908 B Windows, 1,116 B ubuntu. Same five entries. If the doc XML were written
# with LF on every platform the two numbers would coincide; that is a build change, not a gate change.
# Same five entries, no dependency, no resource - none of the class this gate exists to catch - so this is a
# raise with its reason, not a finding against the package. Headroom to the first red byte (281 KB = 287,744 B) is 555 bytes. Note that this
# gate runs ONLY in the nightly CI `package-size` job: scripts/housekeeping.ps1 never packs, so no local run,
# `-Nightly` included, can see this red. A local pack + Assert-PackageSizeWithinCeiling under -Nightly would
# close that hole; it is the one gate the script does not mirror.
# ─────────────────────────────────────────────────────────────────────────────────────────────────────
#
# RE-MEASURED 2026-09-06 (round-29 Phase 2 gate, task 2.10), at commit f216f33, SDK 10.0.101, Release,
# -p:EnablePackageValidation=false, CI=true, both environments packing the SAME tree:
#   Windows  DwarfMapper.1.0.2-rc.1.nupkg  316,155 B -> floor(316155/1024) = 308 KB   (was 282)
#            DwarfMapper.Testing...nupkg    51,032 B -> floor( 51032/1024) =  49 KB   (was  47)
#   ubuntu   DwarfMapper.1.0.2-rc.1.nupkg  315,638 B -> 308 KB   (the gate's own environment: a
#            DwarfMapper.Testing...nupkg    50,840 B ->  49 KB    mcr.microsoft.com/dotnet/sdk:10.0.101
#                                                                 container, locked restore, from a clean
#                                                                 `git worktree add` of the same commit)
# The two platforms agree on the KB this time — they straddled the boundary at the round-28 measurement —
# so the "larger measurement" rule and the "same tree green wherever the gate runs" rule pick the same
# number: 308 and 49. Headroom to the first red byte (309 KB = 316,416 B): 261 B on Windows, 778 B on
# ubuntu. For DwarfMapper.Testing (50 KB = 51,200 B): 168 B and 360 B.
#
# WHERE THE ~27 KB WENT, entry by entry (deflated bytes, the rc7 pack of 2026-09-02 -> this tree; raw sizes
# in the same order). Measured by diffing the two .nupkg central directories, not estimated:
#   analyzers/.../DwarfMapper.Generator.dll   192,441 -> 211,433   (raw 583,680 -> 639,488)  +18,992
#   analyzers/.../DwarfMapper.CodeFixes.dll    11,192 ->  17,230   (raw  24,576 ->  36,864)   +6,038
#   README.md                                  25,328 ->  27,595   (raw  74,568 ->  80,105)   +2,267
#   lib/net10.0/DwarfMapper.dll                18,079 ->  18,063   (raw unchanged at 42,496)     -16
#   DwarfMapper.nuspec                            761 ->     773                                  +12
#   (total 287,591 -> 314,885 deflated = +27,294; the .psmdcp part is NuGet's random name, not payload)
# The Generator growth is round 29's pipeline work — TransferModelShape/LayoutHygiene, DWARF101, DWARF103,
# DWARF106, DWARF107, the DWARF070 extension and roughly sixteen fixed emission sites. The CodeFixes growth
# is one new provider, ConvertToRecordStructCodeFixProvider. The README growth is the transfer-model-struct
# sections and the regenerated quality badges. SAME FIVE ENTRIES AS BEFORE: no new dependency, no new
# resource, nothing newly shipping that should not — none of the class this gate exists to catch — so this
# is a raise with its reason, not a finding against the package. DwarfMapper.xml is byte-identical to rc7's
# and no longer appears in the delta at all.
# ─────────────────────────────────────────────────────────────────────────────────────────────────
#
# RE-MEASURED 2026-09-07, in the commit that WITHDREW the [GenerateView] endpoint (round 29 Phase 1;
# Issues/round29/WITHDRAWN-generated-views.md). SDK 10.0.101, Release, -p:EnablePackageValidation=false,
# CI=true, packed from this worktree:
#   Windows  DwarfMapper.1.0.2-rc.1.nupkg  316,224 B -> floor(316224/1024) = 308 KB   (was 318)
#            DwarfMapper.Testing...nupkg    51,039 B -> floor( 51039/1024) =  49 KB   (UNCHANGED)
# 316,224 is the LARGER of two packs taken in this session (316,223 and 316,224), so the number below does
# not rest on a single sample. ONLY WINDOWS WAS MEASURED and the ceiling is stated with that limit: no
# ubuntu container was available here. It is the safe direction — Windows measured the LARGER of the two at
# every round-28/29 pairing (287,189 vs 286,985; 316,155 vs 315,638, a ~200-500 B CRLF-vs-LF difference in
# DwarfMapper.xml and the nuspec) — and applying that offset puts ubuntu near 315,700 B, the same 308 KB.
# The nightly `package-size` job is the only place this gate runs at all.
#
# THE CEILING CAME DOWN, 318 -> 308, and it did NOT come down to where it started. Entry by entry against
# the LAST PRE-VIEW LOCAL PACK (the 8e11b52 tree, 316,131 B, whose table the Phase 1 note recorded), raw /
# deflated bytes:
#   analyzers/.../DwarfMapper.Generator.dll   639,488 / 211,436 -> 639,488 / 211,491   +55
#   DwarfMapper.nuspec                          1,370 /     746 ->   1,417 /     776   +30
#   analyzers/.../DwarfMapper.CodeFixes.dll    36,864 /  17,227 ->  36,864 /  17,236    +9
#   lib/net10.0/DwarfMapper.dll                42,496 /  18,066 ->  42,496 /  18,066     0
#   lib/net10.0/DwarfMapper.xml               168,571 /  38,638 -> 168,571 /  38,638     0
#   README.md                                  80,105 /  27,595 ->  80,105 /  27,595     0
#   _rels/.rels                                   505 /     287 ->     505 /     285    -2
#   (total deflated +92, and 316,131 + 92 = 316,223 exactly; the .psmdcp part is NuGet's random name,
#    not payload, and is excluded)
#
# THE READING THAT SURVIVES THE NUMBERS, and the reason this paragraph is longer than the table. Two rows
# moved with their RAW SIZE UNCHANGED. That is NOT "compression noise": deflate is deterministic, so a
# different compressed size means different bytes, and it is worth naming which:
#   * Generator.dll (+55). The generator is not back to its pre-view self: it KEEPS Identifiers.EscapeTypeName
#     and the doc comment carrying that helper's measurement, which the pre-view tree never had. Measured,
#     not assumed — `git diff f216f33 -- src/DwarfMapper.Generator/` is exactly that one added method. A
#     method's worth of IL and metadata fits inside the PE's existing file-alignment padding, so the RAW
#     size cannot show it and only the compressed size can. NOT ALL 55 BYTES ARE THAT METHOD, though: the
#     next row shows an assembly with byte-identical SOURCE moving 9 bytes across the same two packs, so
#     whatever did that is in this row too. The split is not pinned here and is not worth pinning.
#   * nuspec (+47 raw). NuGet embeds `<repository branch=... commit=... />`. So the nuspec's SIZE tracks the
#     BRANCH NAME and its BYTES track the COMMIT SHA: this package can never be byte-identical across two
#     commits however unchanged the code, and it changes size if the branch is renamed. The baseline's
#     shorter element is the same cause the Phase 1 note named for its own odd rows — THE BASELINE CAME FROM
#     A DIFFERENT CHECKOUT (there, a `C:/dmbase` worktree whose path leaks into the PE; here, visible in
#     plain text instead of inside a PE).
#   * CodeFixes.dll (+9) with `git diff f216f33 -- src/DwarfMapper.CodeFixes/` EMPTY — byte-identical source,
#     different bytes out. Same reading: THE BASELINE WAS BUILT SOMEWHERE ELSE. Which PE bytes carry that
#     difference is deliberately NOT claimed: `CI=true` sets ContinuousIntegrationBuild, so paths are mapped
#     out, and the control below shows one assembly reproducing byte-for-byte across the two packs — so a
#     bare "the path leaks into the PE" would be contradicted by this session's own evidence. The nuspec
#     row above is where the differing checkout is visible in plain text, and it is the strongest thing in
#     this block; the honest statement here is that the baseline's build environment differed and the
#     channel is unpinned.
#   * .rels (-2). Its only variable content is the random .psmdcp part name NuGet generates per pack, so a
#     byte here is not attributable to the tree at all.
# THE CONTROL that makes those four legible: DwarfMapper.dll, DwarfMapper.xml and README.md came out
# BYTE-IDENTICAL to the baseline. The runtime source IS identical to the pre-view tree
# (`git diff f216f33 -- src/DwarfMapper/` is empty) and the deterministic build reproduced it exactly. A
# comparison in which nothing matched would prove nothing about the rows that moved.
#
# THE OPERATIONAL CONCLUSION, now with a demonstration in each direction: ASSUME ANY CHANGE MOVES THIS
# NUMBER AND RE-MEASURE; do not reason about which way it went. Phase 1 DELETED two predicates and a
# paragraph and the package GREW 145 B. This commit deleted ~1,100 lines of generator and the package
# landed 92 B ABOVE the tree that never had them. Same entries as before either way: no new dependency, no
# new resource, nothing newly shipping — none of the class this gate exists to catch.
#
# Headroom to the first red byte (309 KB = 316,416 B): 192 B on Windows. That is TIGHT and deliberately so
# — R1 forbids a cushion — and it is 192 B against a pack-to-pack drift measured at 1 byte in this session
# (the Phase 1 note measured a 3-byte spread over four packs). For DwarfMapper.Testing (50 KB = 51,200 B):
# 161 B, and its 49 KB is re-measured in this commit, not merely carried.
# ─────────────────────────────────────────────────────────────────────────────────────────────────────
#
# RE-MEASURED 2026-09-07, in the commit that made the generator structurally incapable of emitting a broken
# identifier (round 29, task 1.y). SDK 10.0.101, Release, -p:EnablePackageValidation=false, packed twice
# from this worktree:
#   Windows  DwarfMapper.1.0.2-rc.1.nupkg  317,532 B -> floor(317532/1024) = 310 KB   (was 308)
#            DwarfMapper.Testing...nupkg    51,060 B -> floor( 51060/1024) =  49 KB   (UNCHANGED)
# 317,532 is the LARGER of two packs in this session (317,531 and 317,532), so the number does not rest on
# a single sample. ONLY WINDOWS WAS MEASURED, stated with that limit exactly as the previous block states
# it: no ubuntu container was available here. Windows has measured the LARGER of the pair at every
# round-28/29 pairing (287,189 vs 286,985; 316,155 vs 315,638 — a ~200-500 B CRLF-vs-LF difference in
# DwarfMapper.xml and the nuspec), so applying that offset puts ubuntu near 317,000-317,300 B, which is
# 309 KB. The ceiling takes the LARGER of the two, 310, per the rule the round-28 block states: the same
# tree must be green wherever the gate is run, and 309 would be red on every Windows pack.
#
# WHERE THE ~1.2 KB WENT, entry by entry, against a pack of cce2977 (the [GenerateView]-withdrawal commit,
# this task's parent) taken from a `git worktree add` in the SAME session so the toolchain is held fixed.
# Deflated bytes, measured by diffing the two .nupkg central directories:
#   analyzers/.../DwarfMapper.Generator.dll   211,522 -> 212,763   +1,241
#   DwarfMapper.nuspec                            745 ->     776      +31
#   lib/net10.0/DwarfMapper.dll                18,106 ->  18,084      -22
#   analyzers/.../DwarfMapper.CodeFixes.dll    17,275 ->  17,254      -21
#   (total +1,229; 316,303 + 1,229 = 317,532 exactly. The .psmdcp part is NuGet's random name, not payload.)
#
# THE READING. One row carries the change and it is the expected one: Generator.dll +1,241 B for the Emit*
# computed properties on six model records, Identifiers.Unescaped, and the ~40 emission sites rewritten to
# go through them — plus their doc comments, which are the measurement this task exists to stop being
# rediscovered. SAME FOUR ENTRIES AS BEFORE: no new dependency, no new resource, nothing newly shipping
# that should not, which is the class this gate exists to catch. The two NEGATIVE rows are the previous
# block's own finding restated: the baseline was built in a DIFFERENT CHECKOUT (a temporary worktree, whose
# detached HEAD also explains the nuspec's `<repository commit=.../>` moving 31 B), and DwarfMapper.dll's
# source is untouched by this task — `git diff cce2977 -- src/DwarfMapper/` is empty — so a 22-byte move
# there is the same unpinned build-environment channel, not payload.
#
# Headroom to the first red byte (311 KB = 318,464 B): 932 B on Windows. For DwarfMapper.Testing
# (50 KB = 51,200 B): 140 B, and its 49 KB is re-measured in this commit rather than merely carried.
# ─────────────────────────────────────────────────────────────────────────────────────────────────────
#
# RE-MEASURED 2026-09-07, in the commit that added [MapShare] and the immutability proof (round 29, task
# 3.1). SDK 10.0.101, Release, -p:EnablePackageValidation=false, packed twice from this worktree:
#   Windows  DwarfMapper.1.0.2-rc.1.nupkg  322,630 B -> floor(322630/1024) = 315 KB   (was 310)
#            DwarfMapper.Testing...nupkg    51,060 B -> floor( 51060/1024) =  49 KB   (UNCHANGED)
# 322,630 is the LARGER of two packs in this session (322,629 and 322,630). ONLY WINDOWS WAS MEASURED, and
# that limit is stated exactly as the two blocks above state it: no ubuntu container was available here.
# Windows has measured the LARGER of the pair at every round-28/29 pairing (a ~200-500 B CRLF-vs-LF
# difference in DwarfMapper.xml and the nuspec), so ubuntu lands near 322,100-322,400 B, which is 314 KB.
# The ceiling takes the LARGER of the two, 315, per the round-28 rule: the same tree must be green wherever
# the gate is run, and 314 would be red on every Windows pack.
#
# WHERE THE 5,200 B WENT, entry by entry, against a pack of 3c2c1ef (this task's parent) taken from a
# `git worktree add` in the SAME session so the toolchain is held fixed. Deflated bytes, from the two
# .nupkg central directories:
#   analyzers/.../DwarfMapper.Generator.dll   212,737 -> 216,730   +3,993
#   lib/net10.0/DwarfMapper.xml                38,638 ->  39,649   +1,011
#   lib/net10.0/DwarfMapper.dll                18,064 ->  18,201     +137
#   DwarfMapper.nuspec                            744 ->     776      +32
#   analyzers/.../DwarfMapper.CodeFixes.dll    17,231 ->  17,257      +26
#   _rels/.rels                                   285 ->     286       +1
#   (README.md, [Content_Types].xml and the .psmdcp are byte-identical; total +5,200, and
#    317,430 + 5,200 = 322,630 exactly.)
#
# THE READING. Two rows carry the change and both are the expected ones. Generator.dll +3,993 B is
# ImmutabilityProof.cs (the deep-immutability proof), MapperExtractor.Share.cs (the per-member decision),
# the DWARF104 descriptor with its message and help text — descriptor strings are payload, not comments —
# and the emitter's guard branch. DwarfMapper.xml +1,011 B is MapShareAttribute's own XML documentation,
# whose <remarks> spell out the three tiers and what the caller is asserting; that page is what a consumer
# sees in IntelliSense, so it is shipped weight on purpose. DwarfMapper.dll +137 B is the attribute type
# itself: a sealed class, one constructor, one property. SAME NINE ENTRIES AS BEFORE — no new dependency,
# no new resource, nothing newly shipping, which is the class this gate exists to catch.
#
# The three small rows are the previous block's own finding restated rather than re-derived: the baseline
# was packed in a DIFFERENT CHECKOUT (a detached-HEAD worktree, which is also why the nuspec's
# `<repository commit=.../>` moves 32 B), and `git diff 3c2c1ef HEAD -- src/DwarfMapper.CodeFixes/` is
# EMPTY — so CodeFixes.dll's +26 B is that unpinned build-environment channel, not payload.
#
# Headroom to the first red byte (316 KB = 323,584 B): 954 B on Windows. For DwarfMapper.Testing
# (50 KB = 51,200 B): 140 B, and its 49 KB is re-measured in this commit rather than merely carried.
# ──────────────────────────────────────────────────────────────────────────────────────────────────────────
#
# RE-MEASURED AGAIN 2026-09-07, in the commit that fixed the dropped [MapProperty] modifier and the two
# refusals that were not true (round 29, task 3.1, review round). The block above was measured one commit
# earlier, and this file's own rule is to ASSUME ANY CHANGE MOVES THIS NUMBER AND RE-MEASURE rather than
# reason about which way it went - so it was packed again, twice, on the same SDK 10.0.101 / Release /
# -p:EnablePackageValidation=false:
#   Windows  DwarfMapper.1.0.2-rc.1.nupkg  322,694 B -> floor(322694/1024) = 315 KB   (UNCHANGED)
#            DwarfMapper.Testing...nupkg    51,057 B -> floor( 51057/1024) =  49 KB   (UNCHANGED)
# 322,694 is the LARGER of the two packs in this session (322,693 and 322,694). ONLY WINDOWS, with the same
# stated limit and the same CRLF-vs-LF reasoning as the block above.
#
# THE +64 B, entry by entry against that block's own 322,630 measurement. Deflated bytes, from the two
# .nupkg central directories:
#   analyzers/.../DwarfMapper.Generator.dll   216,730 -> 216,807     +77
#   _rels/.rels                                   286 ->     287      +1
#   lib/net10.0/DwarfMapper.xml                39,649 ->  39,649       0
#   analyzers/.../DwarfMapper.CodeFixes.dll    17,257 ->  17,253      -4
#   lib/net10.0/DwarfMapper.dll                18,201 ->  18,194      -7
#   DwarfMapper.nuspec                            776 ->     773      -3
#   (README.md, [Content_Types].xml and the .psmdcp are byte-identical; total +64, and
#    322,630 + 64 = 322,694 exactly.)
#
# THE READING. One row carries the change and it is the only one that could: Generator.dll +77 B is the
# widened modifier gate in ResolveExplicitMaps (the `hasExtras` lookup and the `which` ternary), the
# collection/dictionary check moved ahead of the proof, the cycle guard keyed on the constructed type, and
# the four new message literals - descriptor and message strings are payload, not comments. SAME NINE
# ENTRIES AS BEFORE. The four small rows are noise on channels this file has already characterised: no
# source under src/DwarfMapper/ or src/DwarfMapper.CodeFixes/ changed in that commit
# (`git diff 7e112c7 HEAD -- src/DwarfMapper/ src/DwarfMapper.CodeFixes/` is empty), and the nuspec moves
# with the `<repository commit=.../>` sha, which is a different sha by construction.
#
# Headroom to the first red byte (316 KB = 323,584 B): 890 B on Windows. For DwarfMapper.Testing
# (50 KB = 51,200 B): 143 B. Both ceilings are re-measured in this commit rather than merely carried.
# ─────────────────────────────────────────────────────────────────────────────────────────────────────
# RE-MEASURED 2026-09-07, in the commit that added [MapDenseEnumKeys] and the dense-enum range proof
# (round 29, task 3.2). SDK 10.0.101, Release, -p:EnablePackageValidation=false, packed twice from this
# worktree:
#   Windows  DwarfMapper.1.0.2-rc.1.nupkg  329,154 B -> floor(329154/1024) = 321 KB   (was 315)
#            DwarfMapper.Testing...nupkg    51,056 B -> floor( 51056/1024) =  49 KB   (UNCHANGED)
# 329,154 is the LARGER of the two packs in this session (329,153 and 329,154). ONLY WINDOWS WAS MEASURED,
# and that limit is stated exactly as the three blocks above state it: no ubuntu container was available
# here. Windows has measured the LARGER of the pair at every round-28/29 pairing (a ~200-500 B CRLF-vs-LF
# difference in DwarfMapper.xml and the nuspec), so ubuntu lands near 328,650-328,950 B, which is still
# 321 KB. The ceiling takes the LARGER of the two per the round-28 rule: the same tree must be green
# wherever the gate is run.
#
# WHERE THE 6,534 B WENT, entry by entry, against a pack of aa6eb7a (this task's parent) taken from a
# `git worktree add` in the SAME session so the toolchain is held fixed. Deflated bytes, from the two
# .nupkg central directories:
#   analyzers/.../DwarfMapper.Generator.dll   216,800 -> 221,835   +5,035
#   lib/net10.0/DwarfMapper.xml                39,649 ->  40,930   +1,281
#   lib/net10.0/DwarfMapper.dll                18,177 ->  18,348     +171
#   DwarfMapper.nuspec                            746 ->     775      +29
#   analyzers/.../DwarfMapper.CodeFixes.dll    17,230 ->  17,249      +19
#   _rels/.rels                                   287 ->     286       -1
#   (README.md and [Content_Types].xml are byte-identical; the .psmdcp part is NuGet's random name, not
#    payload, and its 642 B moves from one name to the other. Total +6,534, and
#    322,620 + 6,534 = 329,154 exactly.)
#
# THE READING. Two rows carry the change and both are the expected ones. Generator.dll +5,035 B is
# DenseEnumProof.cs (the range proof over every declared enum member and the helper it authorises),
# MapperExtractor.DenseEnum.cs (the per-member decision plus the directive's own name/duplicate/conflict
# validation), the two resolution sites, the new DWARF092 arm for this directive, and the DWARF105
# descriptor with its message and help text - descriptor and message strings are payload, not comments,
# and this feature's refusals carry a sentence each by design. DwarfMapper.xml +1,281 B is
# MapDenseEnumKeysAttribute's own XML documentation, whose <remarks> state what is proven, what is
# caller-visible at run time and why [Flags] is refused; that page is what a consumer sees in IntelliSense,
# so it is shipped weight on purpose. DwarfMapper.dll +171 B is the attribute type itself: a sealed class,
# one constructor, one property, one settable int. SAME NINE ENTRIES AS BEFORE - no new dependency, no new
# resource, nothing newly shipping, which is the class this gate exists to catch.
#
# The two small rows are the previous blocks' own finding restated rather than re-derived: the baseline was
# packed in a DIFFERENT CHECKOUT (a detached-HEAD worktree, which is also why the nuspec's
# `<repository commit=.../>` moves 29 B), and `git diff aa6eb7a -- src/DwarfMapper.CodeFixes/` is EMPTY -
# so CodeFixes.dll's +19 B is that unpinned build-environment channel, not payload.
#
# THIS IS AN OBSERVABILITY RATCHET, NOT A BUDGET. 315 -> 321 KB is what a real feature costs and the number
# is re-measured rather than defended; nothing about the design was shaped to fit under the old ceiling.
#
# ── RE-MEASURED 2026-09-09, AND FOR THE FIRST TIME IN THE CONTAINER CI ACTUALLY USES ────────────────
#
# The package-size job runs on ubuntu-24.04 with SDK 10.0.101 (.github/workflows/ci.yml, `package-size`),
# nightly-cron only. Every ceiling before this one was measured on Windows and the ubuntu figure was
# ARGUED - the round-29 ledger says so in as many words: "Ubuntu package size is INFERRED, not measured
# (no container available)". It is measured now, in mcr.microsoft.com/dotnet/sdk:10.0.101, against a copy
# of the tree with bin/obj excluded, and the argument was wrong in a way that mattered.
#
#   tree                       ubuntu sdk:10.0.101      Windows local 10.0.101
#   HEAD, no lens oracle        51,376 B  = 50 KB        51,591 B  = 50 KB
#   + the lens oracle           53,550 B  = 52 KB        53,770 B  = 52 KB
#
# TWO SEPARATE FACTS, AND ONLY ONE OF THEM IS THIS COMMIT'S DOING.
#
# (1) THE 49 KB CEILING WAS ALREADY RED AT HEAD, ON BOTH PLATFORMS. 50 > 49, so the nightly job fails
#     today for reasons that predate the lens oracle. It was set at 8e11b52 (2026-09-06) as "re-measured
#     on both platforms" and has drifted since; the package embeds README.md (81,573 B uncompressed, the
#     single largest entry), so every documentation edit moves it and NOTHING RUNS THE GATE - the job is
#     `schedule`/`workflow_dispatch` only, so a push-time red is structurally impossible to see. That is
#     the CI-nightly finding recorded in Issues/round30/CI-NIGHTLY-REVIEW.md, not a consequence of this
#     change, and it is stated here rather than absorbed silently into a raise.
#
# (2) THE LENS ORACLE ITSELF COSTS +2,174 B compressed (ubuntu; +2,179 B on Windows), measured A/B on the
#     SAME tree, platform and SDK - pack twice, once with the two files removed and PublicAPI.Unshipped
#     reset. Entry by entry, uncompressed:
#
#       lib/net10.0/DwarfMapper.Testing.dll     34,304 -> 35,840   +1,536
#       lib/net10.0/DwarfMapper.Testing.xml     17,854 -> 24,584   +6,730
#       (README.md, the nuspec, _rels/.rels and [Content_Types].xml are byte-identical; the .psmdcp part
#        is NuGet's random name, not payload.)
#
#     SAME ENTRY SET - no new dependency, no new resource, nothing newly shipping, which is the class this
#     gate exists to catch. The .xml row is four times the .dll row and that is deliberate: LensLaws'
#     <remarks> state both laws, why the pre-existing destination is the whole point, and why PutPut does
#     not hold for a conditional mapper. That page is what a consumer sees in IntelliSense at the moment
#     they decide whether their mapper may assert the law, so it is shipped weight on purpose.
#
# THIS IS AN OBSERVABILITY RATCHET, NOT A BUDGET. 49 -> 52 KB is what a measured 50 plus a real feature
# costs; nothing about the design was shaped to fit under the old number.
#
# ── AND THE PREDICTION IN THIS VERY BLOCK CAME TRUE THE SAME DAY ─────────────────────────────────────
#
# The paragraph above ended "DwarfMapper measures EXACTLY 321 KB on ubuntu, 536 B from red, so the next
# README edit of any size reds it too". The next README edit was in the same session - the lens oracle's
# own documentation section - and on WINDOWS it did exactly that. Re-measured at 23b392b:
#
#   DwarfMapper              ubuntu sdk:10.0.101  329,196 B = 321 KB   Windows 10.0.101  329,799 B = 322 KB
#   DwarfMapper.Testing      ubuntu               53,552 B  =  52 KB   Windows            53,779 B =  52 KB
#
# The repo's rule is that the ceiling is the LARGER of the two, so DwarfMapper goes 321 -> 322. Windows
# packs 603 B larger here (CRLF in README.md and the XML doc; every DLL is byte-identical), inside the
# 200-330 B band the earlier comparisons recorded - so the direction was right and only the magnitude
# was new.
#
# ENTRY BY ENTRY against a pack of the same tree with README.md reverted to 1a3c0f7, uncompressed:
#
#   README.md                                 80,105 -> 81,577   +1,472
#   (DwarfMapper.nuspec, [Content_Types].xml, _rels/.rels, analyzers/.../DwarfMapper.CodeFixes.dll,
#    analyzers/.../DwarfMapper.Generator.dll, lib/net10.0/DwarfMapper.dll and .xml are ALL byte-identical;
#    the .psmdcp part is NuGet's random name, not payload.)
#
# ONE ROW, AND IT IS DOCUMENTATION. Nothing in the shipped code moved - which is the whole point of an
# observability ratchet, and also the clearest possible argument for the round-30 item recorded in
# Issues/round30/CI-NIGHTLY-REVIEW.md: a code-size gate that a prose edit can red is measuring the wrong
# thing half the time. Either stop packing README.md or ceiling it separately.
#
# R1 SAYS THE RAISE BELONGS IN THE COMMIT THAT CAUSED THE GROWTH, AND IT DID NOT. e25620c added the
# README section; at that point the package had only been measured in the container, where it still
# passed at 321. The Windows red surfaced one commit later, at the rc pack. Stated rather than
# backdated: the rule was missed because only one platform was measured, which is the same defect the
# block above this one exists to record.
#
# (README.md reads 81,573 B in the DwarfMapper.Testing block above and 81,577 B here: 6e402db added 4 B
# between the two measurements, renaming ObjectFactory to ObjectFactoryV2 twice. Both are correct as of
# when they were taken.)
#
# Headroom to the first red byte: DwarfMapper (323 KB = 330,752 B) 953 B on Windows, 1,556 B on ubuntu.
# DwarfMapper.Testing (53 KB = 54,272 B) 493 B on Windows, 720 B on ubuntu.
#
# RE-MEASURED 2026-10-11 (round 31 merged as 24a31de; measured at that tree): DwarfMapper 322 -> 353,
# DwarfMapper.Testing 52 -> 53. The gate had been red on every nightly since before the merge - round 30's own
# final master (b688bb9) already failed it on 2026-09-27/28 - and nobody re-measured, so this raise covers both
# rounds' growth; R1 was missed twice, stated rather than backdated.
#
#   mcr.microsoft.com/dotnet/sdk:10.0.101 (the gate's platform), git archive of the tree, Release:
#     DwarfMapper.1.0.2-rc.1.nupkg           361,591 B   floor 353 KB
#     DwarfMapper.Testing.1.0.2-rc.1.nupkg    54,474 B   floor  53 KB
#   Windows, SDK 10.0.101, same tree: 362,228 B (+637) and 54,669 B (+195) - floor 353 / 53, so both
#   platforms agree on the ceiling.
#
# ENTRY BY ENTRY, round 30 (b688bb9) -> round 31, compressed bytes, packed on Windows:
#
#   analyzers/dotnet/cs/DwarfMapper.Generator.dll   +12,197   Dwarf.Map interceptors (T26), DWARF112-115, the
#                                                             projection work (T10/T13/T16/T17)
#   lib/net10.0/DwarfMapper.xml                      +4,043   docs of the new public API
#   lib/net10.0/DwarfMapper.dll                      +1,315   Dwarf, RegisterMany, DwarfCollectionMap
#   build/ and buildTransitive/DwarfMapper.props     +1,080   new: PublishAot visibility (T17), interceptors (T26)
#   README.md                                          +541   in BOTH packages - the Testing package's whole delta
#
# Every row is intended round-31 content; nothing started shipping that should not.
#
# Headroom to the first red byte: DwarfMapper (354 KB = 362,496 B) 268 B on Windows, 905 B on ubuntu.
# DwarfMapper.Testing (54 KB = 55,296 B) 627 B on Windows, 822 B on ubuntu.
#
# RE-MEASURED 2026-10-13 (round 33, at a4efa68): DwarfMapper 353 -> 362, DwarfMapper.Testing unchanged at 53.
# The first master nightly after round 32 (6abd8c1, 2026-10-13) failed this gate; round 32 (80b5a68) carried
# the growth and did not re-measure, so R1 was missed a third time - stated rather than backdated.
#
#   mcr.microsoft.com/dotnet/sdk:10.0.101, clone of the tree, CI=true, the job's own pack commands:
#     80b5a68 (round 32)   DwarfMapper 370,058 B   Testing 54,621 B   floor 361 / 53
#     6abd8c1 (master)     DwarfMapper 370,053 B   Testing 54,624 B   floor 361 / 53
#     a4efa68 (round 33)   DwarfMapper 370,598 B   Testing 54,626 B   floor 361 / 53
#   Windows, SDK 10.0.101, a4efa68: 370,775 B (+177) and 54,653 B - floor 362 / 53. The ceiling is the
#   higher floor, so both platforms agree on it.
#
# ENTRY BY ENTRY, round 31 (24a31de) -> round 33 (a4efa68), compressed bytes, packed on Windows:
#
#   analyzers/dotnet/cs/DwarfMapper.Generator.dll    +7,514   AllowNull / [MapClone] / KeepDefault intents,
#                                                             DWARF116, DWARFR16, the DWARF070 skip-guard fix
#                                                             (round 32); the List/ImmutableArray widen and the
#                                                             Preserve fast-path gates (round 33)
#   lib/net10.0/DwarfMapper.xml                        +868   docs of the new public attribute surface
#   lib/net10.0/DwarfMapper.dll                        +227   MapCloneAttribute, the new MapProperty members
#   README.md                                           +23   in BOTH packages - the Testing package's whole delta
#
# Every row is intended round-32/33 content; nothing started shipping that should not.
#
# Headroom to the first red byte: DwarfMapper (363 KB = 371,712 B) 937 B on Windows, 1,114 B on ubuntu.
# DwarfMapper.Testing (54 KB = 55,296 B) 643 B on Windows, 670 B on ubuntu.
#
# RE-MEASURED 2026-10-27 (round 34, at a3b135d): DwarfMapper unchanged at 362, DwarfMapper.Testing 53 -> 56.
# B5 (5ed2f45) grew the Testing package and did not re-measure, so R1 was missed a fourth time: the first full-ci
# run on PR #11 (fc0ae37, run 40558858454) failed this gate at 56 KB. Stated rather than backdated.
#
#   mcr.microsoft.com/dotnet/sdk:10.0.101, clone of the tree, CI=true, the job's own pack commands:
#     4a169a4 (master)     DwarfMapper 370,900 B   Testing 54,598 B   floor 362 / 53
#     a3b135d (round 34)   DwarfMapper 371,023 B   Testing 57,883 B   floor 362 / 56
#   Windows, SDK 10.0.101, CI=true, a3b135d: 371,224 B (+201) and 57,934 B (+51) - floor 362 / 56. The ceiling
#   is the higher floor, so both platforms agree on it.
#
# ENTRY BY ENTRY, master (4a169a4) -> round 34 (a3b135d), compressed bytes, packed in the container:
#
#   lib/net10.0/DwarfMapper.Testing.dll              +2,732   B5: an interface whose only implementation did
#                                                             not load is reported, read from metadata
#   lib/net10.0/DwarfMapper.Testing.xml                +557   its documentation
#   analyzers/dotnet/cs/DwarfMapper.Generator.dll      +125   DWARFR17 and null directive names (B1, B2)
#
# Every row is intended round-34 content; nothing started shipping that should not. README.md is unchanged.
#
# Headroom to the first red byte: DwarfMapper (363 KB = 371,712 B) 488 B on Windows, 689 B on ubuntu.
# DwarfMapper.Testing (57 KB = 58,368 B) 434 B on Windows, 485 B on ubuntu.
#
# RE-MEASURED 2026-11-13 (round 35, at 93d8b01): DwarfMapper 362 -> 363, DwarfMapper.Testing 56 -> 57.
# R1 was missed a fifth time, and again by a change nobody thinks of as code: the README, which is packed into both
# packages, grew with nineteen documentation corrections. Nothing on the pull request said so, because this gate
# ran only in the nightly tier; found by rehearsing the job before the merge. The job runs on every event since
# this commit (it takes under a minute on a runner), so the sixth time is a red check on the change that causes it.
#
#   mcr.microsoft.com/dotnet/sdk:10.0.101, clone of the tree, CI=true, the job's own pack commands:
#     018faeb (PR #11's head)   DwarfMapper 371,020 B   Testing 57,880 B   floor 362 / 56
#     93d8b01 (round 35)        DwarfMapper 371,889 B   Testing 58,478 B   floor 363 / 57
#   Windows, SDK 10.0.101, CI=true, 93d8b01: 372,075 B (+186) and 58,526 B (+48) - floor 363 / 57 on both platforms.
#
# ENTRY BY ENTRY, 018faeb -> 93d8b01, compressed bytes, packed in the container:
#
#   README.md                                          +593   in BOTH packages - nearly all of the Testing
#                                                             package's delta: the .NET 11 statement, the collection
#                                                             shapes, DWARF060, the repository layout
#   analyzers/dotnet/cs/DwarfMapper.Generator.dll      +227   DWARF075 for a copied collection leaf under Preserve;
#                                                             every generated helper family known as generated (T1)
#   lib/net10.0/DwarfMapper.xml                         +35   the ImplicitConversions doc (T3)
#   the rest (nuspec, .rels, dll timestamps' entropy)   +14 / +5
#
# Every row is intended round-35 content; nothing started shipping that should not.
#
# Headroom to the first red byte: DwarfMapper (364 KB = 372,736 B) 661 B on Windows, 847 B on ubuntu.
# DwarfMapper.Testing (58 KB = 59,392 B) 866 B on Windows, 914 B on ubuntu.
#
# RE-MEASURED 2026-11-13 (round 35 T2, at bb67d0e): DwarfMapper 363 -> 364, DwarfMapper.Testing unchanged at 57.
# The first re-measure made on a red PRE-push check instead of a red nightly: the job's rehearsal at the commit
# that grew the generator, the same day the gate moved to every event.
#
#   mcr.microsoft.com/dotnet/sdk:10.0.101, clone of the tree, CI=true, the job's own pack commands:
#     93d8b01 (before T2)   DwarfMapper 371,889 B   Testing 58,478 B   floor 363 / 57
#     bb67d0e (T2)          DwarfMapper 372,763 B   Testing 58,473 B   floor 364 / 57
#   Windows, SDK 10.0.101, CI=true, bb67d0e: 372,950 B (+187) and 58,531 B (+58) - floor 364 / 57 on both platforms.
#
# ENTRY BY ENTRY, 93d8b01 -> bb67d0e, compressed bytes, packed in the container:
#
#   analyzers/dotnet/cs/DwarfMapper.Generator.dll      +879   T2: a nested helper for a declared pair reads the
#                                                             method's own directives; the block-copy gate asks
#                                                             about them
#   the rest (nuspec, .rels, dll timestamps' entropy)    -5
#
# Intended round-35 content; nothing started shipping that should not.
#
# Headroom to the first red byte: DwarfMapper (365 KB = 373,760 B) 810 B on Windows, 997 B on ubuntu.
# DwarfMapper.Testing (58 KB = 59,392 B) 861 B on Windows, 919 B on ubuntu.
#
# RE-MEASURED 2026-11-13 (round 35 T12-T15 and T4, at a352851): DwarfMapper 364 -> 366, DwarfMapper.Testing 57.
# Again on a red PRE-push rehearsal of this job (366 KB over 364), not on a red run.
#
#   mcr.microsoft.com/dotnet/sdk:10.0.101, clone of the tree, CI=true, the job's own pack commands:
#     bb67d0e (T2)              DwarfMapper 372,763 B   Testing 58,473 B   floor 364 / 57
#     a352851 (T12-T15, T4)     DwarfMapper 375,384 B   Testing 58,481 B   floor 366 / 57
#   Windows, SDK 10.0.101, CI=true, a352851: 375,570 B (+186) and 58,528 B (+47) - floor 366 / 57 on both platforms.
#
# ENTRY BY ENTRY, bb67d0e -> a352851, compressed bytes, packed in the container:
#
#   analyzers/dotnet/cs/DwarfMapper.Generator.dll    +2,617   the context reaches every caller (a fixed point, T14);
#                                                             a declared mapper method as a collection or dictionary
#                                                             element goes through its context-taking form (T12); a
#                                                             dispatch or flatten method keeps its nested route (T13,
#                                                             T15); DWARF066 reads a positional record's parameter (T4)
#   the rest (.rels, the two runtime dlls' entropy)       +4 and +8
#
# Intended round-35 content; nothing started shipping that should not.
#
# Headroom to the first red byte: DwarfMapper (367 KB = 375,808 B) 238 B on Windows, 424 B on ubuntu - under one
# small generator change, by design: the next one re-measures. DwarfMapper.Testing (58 KB = 59,392 B) 864 B on
# Windows, 911 B on ubuntu.
#
# RE-MEASURED 2026-11-13 (round 35 T16 and T17, at 2b8a480): DwarfMapper 366 -> 368, DwarfMapper.Testing 57.
#
#   mcr.microsoft.com/dotnet/sdk:10.0.101, clone of the tree, CI=true, the job's own pack commands:
#     a352851 (T12-T15, T4)     DwarfMapper 375,384 B   Testing 58,481 B   floor 366 / 57
#     2b8a480 (T16, T17)        DwarfMapper 376,858 B   Testing 58,474 B   floor 368 / 57
#   Windows, SDK 10.0.101, CI=true, 2b8a480: 377,043 B (+185) and 58,521 B (+47) - floor 368 / 57 on both platforms.
#
# ENTRY BY ENTRY, a352851 -> 2b8a480, compressed bytes, packed in the container:
#
#   analyzers/dotnet/cs/DwarfMapper.Generator.dll    +1,482   two diagnostics with their messages (DWARF117,
#                                                             DWARF118); a declared method with a scalar destination
#                                                             takes the conversion route (T16); a flatten method's
#                                                             leaf calls are recorded and asked about (T17)
#   the rest (nuspec, .rels, three dlls' entropy)        -8
#
# Intended round-35 content; nothing started shipping that should not.
#
# Headroom to the first red byte: DwarfMapper (369 KB = 377,856 B) 813 B on Windows, 998 B on ubuntu.
# DwarfMapper.Testing (58 KB = 59,392 B) 871 B on Windows, 918 B on ubuntu.
#
# RE-MEASURED 2026-11-13 (round 35 T18, at 79c7a8f): DwarfMapper 368 and DwarfMapper.Testing 57, both UNCHANGED.
#
#   the same container and commands:
#     29437cc                   DwarfMapper 376,873 B   Testing 58,474 B   floor 368 / 57
#     79c7a8f (T18, DWARF119)   DwarfMapper 377,461 B   Testing 58,478 B   floor 368 / 57
#   analyzers/dotnet/cs/DwarfMapper.Generator.dll  +590   one diagnostic with its message and its check
#
# Headroom to the first red byte on ubuntu, where the gate runs: DwarfMapper 395 B, DwarfMapper.Testing 914 B.
# Windows was not packed again; by the +185 B measured above it would stand about 210 B under. The next generator
# change of any size moves this ceiling.
#
# RE-MEASURED 2026-11-14 (round 35 T20 and T22, at bdb0f1b): DwarfMapper 368 -> 370, DwarfMapper.Testing 57.
#
#   the same container and commands:
#     420e7f8                            DwarfMapper 377,455 B   Testing 58,482 B   floor 368 / 57
#     bdb0f1b (T20, T22, the advisories)  DwarfMapper 379,018 B   Testing 58,598 B   floor 370 / 57
#
# ENTRY BY ENTRY, 420e7f8 -> bdb0f1b, compressed bytes:
#
#   analyzers/dotnet/cs/DwarfMapper.Generator.dll   +1,445   DWARF120 with its message and its pipeline (T22); the
#                                                            stack check and the rule that decides who gets it (T20)
#   README.md                                         +122   the paragraph on a loop through user-written code (both
#                                                            packages carry the README)
#   the rest (nuspec, .rels, dlls' entropy)             -4
#
# Intended round-35 content; nothing started shipping that should not.
#
# Headroom to the first red byte on ubuntu, where the gate runs: DwarfMapper (371 KB = 379,904 B) 886 B,
# DwarfMapper.Testing (58 KB = 59,392 B) 794 B.
#
# RE-MEASURED 2026-11-14 (round 35 T23, the multi-version generator): DwarfMapper 370 -> 624, DwarfMapper.Testing 57.
#
# The owner asked for it (2026-11-14, "Prepare multiversion and if detected .net 11 enable Union mapping"): the
# package now carries the generator TWICE, built against Roslyn 5.0 and against Roslyn 5.12, in
# analyzers/dotnet/roslyn5.0/cs and analyzers/dotnet/roslyn5.12/cs, and the SDK loads one of the two
# (scripts/analyzer-selection-check.sh proves which). The second build is the whole of the growth.
#
#   sdk:10.0.101 container, base 811d735 against the branch, entry by entry, compressed bytes:
#     analyzers/dotnet/cs/DwarfMapper.Generator.dll         260,020 -> moved, byte-identical, to roslyn5.0/cs
#     analyzers/dotnet/roslyn5.12/cs/DwarfMapper.Generator.dll       +259,973   the Roslyn 5.12 build
#     the rest (CodeFixes, lib dll, zip entropy)                            +9
#   package-size job rehearsed on the branch: DwarfMapper 639,207 B (floor 624), Testing 58,599 B (floor 57).
#
# Intended content; nothing started shipping that should not. Each later generator change now lands TWICE in this
# number, once per build.
#
# Headroom to the first red byte on ubuntu, where the gate runs: DwarfMapper (625 KB = 640,000 B) 793 B,
# DwarfMapper.Testing (58 KB = 59,392 B) 793 B.
#
# RE-MEASURED 2026-11-14 (round 35 T23, union mapping and its docs): DwarfMapper 624 -> 636, DwarfMapper.Testing 57.
#
#   sdk:10.0.101 container, 14f8e2d (the two-folder package) against the branch, entry by entry, compressed bytes:
#     analyzers/dotnet/roslyn5.12/cs/DwarfMapper.Generator.dll   +8,987   union mapping: the endpoint and nested
#                                                                         dispatch, pairing, DWARF113/114/035 texts
#     analyzers/dotnet/roslyn5.0/cs/DwarfMapper.Generator.dll    +3,003   the shared half: the seam, the conversion
#                                                                         gate, the [MapTo] refusal, the typed lift
#     README.md                                                    +494   the C# 15 unions section (both packages)
#     the rest (nuspec, CodeFixes, lib dll)                         +10
#   package-size job rehearsed on the branch: DwarfMapper 651,693 B (floor 636), Testing 59,092 B (floor 57).
#
# Intended content; nothing started shipping that should not.
#
# Headroom to the first red byte on ubuntu, where the gate runs: DwarfMapper (637 KB = 652,288 B) 595 B,
# DwarfMapper.Testing (58 KB = 59,392 B) 300 B.
#
# RE-MEASURED 2026-11-15 (round 35, T6 merged into T23): DwarfMapper 636 -> 637, DwarfMapper.Testing 57.
#
# PR #16 (T6, the span map's Vector.Widen loop) landed on feat/round35-t8 and was merged into this branch. On its own
# branch it cost the one-build package 590 B and fit; here its generator code lands twice, once per build.
#
#   sdk:10.0.101 container, 72d85a1 (this branch before the merge) against the merge, entry by entry, compressed bytes:
#     analyzers/dotnet/roslyn5.0/cs/DwarfMapper.Generator.dll    +449   the widen loop: SpanMapWidens, the decision
#                                                                       and the emitted loop
#     analyzers/dotnet/roslyn5.12/cs/DwarfMapper.Generator.dll   +413   the same code in the Roslyn 5.12 build
#     README.md                                                    +57   the span-map sentence on the seven widenings
#                                                                       (both packages)
#     the rest (CodeFixes, lib dll, .rels)                          -2
#   CI measured 72d85a1 at DwarfMapper 651,572 B and Testing 59,111 B (run 43688254637); the container read 17 B under
#   both (651,555 / 59,094), so the merge stands at about 652,489 B and 59,162 B on the runner.
#
# Intended content; nothing started shipping that should not.
#
# Headroom to the first red byte on ubuntu, where the gate runs: DwarfMapper (638 KB = 653,312 B) 823 B,
# DwarfMapper.Testing (58 KB = 59,392 B) 230 B.
#
# RE-MEASURED 2026-11-15 (round 35, T26-T33, the documentation review): DwarfMapper 637 -> 634, DwarfMapper.Testing
# 57 -> 55. Down, so the gate would have stayed green; moved anyway because the ceiling IS the measurement (R1).
#
#   sdk:10.0.404 container, the package-size job rehearsed at 8375af88 (version 1.1.0-rc.1):
#     DwarfMapper.1.1.0-rc.1.nupkg           649,621 B -> floor(649621/1024) = 634 KB
#     DwarfMapper.Testing.1.1.0-rc.1.nupkg    56,436 B -> floor( 56436/1024) =  55 KB
#   The README packed into both packages went from 86,200 B to 80,710 B (the round-29 performance study and the
#   Roadmap removed, links made absolute); the runtime XML doc changed by a few sentences (MaxDepth, GenerateMap,
#   ProvidesMap). Those two account for the movement; no product code changed (one generator comment).
#
# Intended content; nothing started shipping that should not.
#
# Headroom to the first red byte on ubuntu (the container has read ~17 B under the runner): DwarfMapper
# (635 KB = 650,240 B) ~600 B, DwarfMapper.Testing (56 KB = 57,344 B) ~890 B.
#
# RE-MEASURED 2026-11-15 (the inspection round's nullable polyfills, the commit that carries this note): DwarfMapper
# 634 -> 635; DwarfMapper.Testing stays 55. The owner's ruling the same day: package size is not a restriction on an
# improvement - the ceiling records intended growth, it does not ration it.
#
#   sdk:10.0.404 container; the package-size job, rehearsed on this commit's content before the ceiling moved (rig
#   snapshot t35i), went red at 634 (650,526 B is 635 KB). Every entry's compressed bytes, against the last
#   measurement (8375af88) and this commit's parent (6c67e687):
#                                                              8375af88->6c67e687   6c67e687->this commit
#     analyzers/dotnet/roslyn5.0/cs/DwarfMapper.Generator.dll         -29                 +518
#     analyzers/dotnet/roslyn5.12/cs/DwarfMapper.Generator.dll        -46                 +476
#     lib/net10.0/DwarfMapper.dll                                     -11                   +7
#     analyzers/dotnet/cs/DwarfMapper.CodeFixes.dll                    -9                   +1
#     DwarfMapper.nuspec                                               -1                   -1
#   The generator grew by the polyfills it now carries (NotNullWhenAttribute, RequiredMemberAttribute,
#   CompilerFeatureRequiredAttribute) and the metadata they put on the code - the [NotNullWhen] parameters, the
#   `required` members of the pair-config classes and the constructor markers the compiler adds for them - in both
#   builds; the runtime by TryGetReference's [NotNullWhen(true)]. The first column is the inspection round's earlier
#   edits (unused usings and locals), which shrank everything slightly.
#     DwarfMapper.1.1.0-rc.1.nupkg           650,526 B -> floor(650526/1024) = 635 KB
#     DwarfMapper.Testing.1.1.0-rc.1.nupkg    56,431 B -> floor( 56431/1024) =  55 KB
#
# Intended content; nothing started shipping that should not.
#
# Headroom to the first red byte on ubuntu (the container has read ~17 B under the runner): DwarfMapper
# (636 KB = 651,264 B) ~720 B, DwarfMapper.Testing (56 KB = 57,344 B) ~895 B.
# ─────────────────────────────────────────────────────────────────────────────────────────────────────
$script:PackageSizeCeilingsKb = [ordered]@{
    'DwarfMapper'         = 635
    'DwarfMapper.Testing' = 55
}

# ─────────────────────────────────────────────────────────────────────────────────────────────────────
# ILVerify expectations. The stage's rule is "any unverifiable IL fails, EXCEPT these exact methods" —
# and the excuse list is the dangerous half, so both directions are checked and both live here where
# GateBandLogicTests' sibling battery can drive them against fake inputs.
#
# NEVER a blanket suppression: each entry is ONE exact method whose unverifiable IL is accounted for.
# ─────────────────────────────────────────────────────────────────────────────────────────────────────
$script:IlVerifyKnownUnverifiable = [ordered]@{
    # samples/DwarfMapper.Gallery/18_SpanMap.cs lines 25-26: two `stackalloc` buffers in the sample's
    # HAND-WRITTEN Run() — localloc at IL_0003/IL_002F plus the cpblk initializer copy at IL_001E —
    # demonstrating the zero-alloc span overload. stackalloc is unverifiable IL by design. The
    # generator-emitted Mapper::Map(ReadOnlySpan<int>, Span<long>) itself verifies clean.
    'DwarfMapper.Gallery.Ex18.Example::Run()' = 'stackalloc (localloc + cpblk) in hand-written sample code'

    # THE SECOND ENTRY THIS LIST BRIEFLY HELD IS GONE, AND THAT IS THE POINT OF RECORDING IT HERE.
    # On 2026-09-09 ILVerify reported <PrivateImplementationDetails>::InlineArrayAsSpan in the Gallery, caused
    # by the generator's own [MapDenseEnumKeys] fill indexing an inline array at a VARIABLE index. It was
    # allowlisted with the reasoning spelled out. The maintainer's ruling was the opposite: ALL METHODS ARE
    # VERIFIABLE. The fill was re-emitted as a switch over the enum's declared members with CONSTANT slot
    # indices - which Roslyn lowers to InlineArrayElementRef / InlineArrayFirstElementRef, and those verify -
    # so the excuse had nothing left to excuse and was deleted.
    #
    # Nothing in this list may name a method the generator EMITS. The rule is enforced independently of this
    # file by EmittedIlIsVerifiableTests, which compiles the whole golden feature corpus into one assembly and
    # requires ZERO findings with no exceptions list at all - the Gallery needs one only because it also
    # contains hand-written consumer code, which is what the surviving entry above is.
}

# ─────────────────────────────────────────────────────────────────────────────────────────────────────
# Per target: returns the excuse keys that matched, throws naming any finding no excuse covers. Matching
# is an ordinal substring, not a regex, so an entry cannot widen through an unescaped metacharacter - and
# an entry naming a COMPILER-SYNTHESISED method must include the assembly, because such a name is the same
# in every assembly and would otherwise excuse it everywhere. See the InlineArrayAsSpan entry above.
# ─────────────────────────────────────────────────────────────────────────────────────────────────────
function Assert-IlVerifyFindingsExpected {
    param(
        [Parameter(Mandatory)][string]$Target,
        [Parameter(Mandatory)][AllowEmptyCollection()][string[]]$ErrorLines,
        [Parameter(Mandatory)][System.Collections.IDictionary]$Known
    )
    $matched = [System.Collections.Generic.List[string]]::new()
    $unexpected = @()

    foreach ($line in $ErrorLines) {
        $hit = $null
        foreach ($key in $Known.Keys) {
            if ($line.Contains($key, [System.StringComparison]::Ordinal)) { $hit = $key; break }
        }
        if ($null -eq $hit) { $unexpected += $line } elseif (-not $matched.Contains($hit)) { $matched.Add($hit) }
    }

    if ($unexpected.Count -gt 0) {
        throw ("ilverify: unexpected IL errors in ${Target}:`n" + ($unexpected -join "`n"))
    }
    return $matched.ToArray()
}

# ─────────────────────────────────────────────────────────────────────────────────────────────────────
# After every target: an excuse that matched NOTHING is an excuse outliving its case — the same failure
# shape DocFenceScanTests' unconverted list and DocsTeachLiveApiTests' Foreign list are guarded against,
# and the one this stage was missing. Checked ACROSS all targets, because an entry naming a method in the
# Gallery legitimately matches nothing while the runtime assembly is being scanned.
# ─────────────────────────────────────────────────────────────────────────────────────────────────────
function Assert-IlVerifyExcusesAllUsed {
    param(
        [Parameter(Mandatory)][System.Collections.IDictionary]$Known,
        [Parameter(Mandatory)][AllowEmptyCollection()][string[]]$MatchedKeys
    )
    $stale = @($Known.Keys | Where-Object { $MatchedKeys -notcontains $_ })
    if ($stale.Count -gt 0) {
        throw ("ilverify: known-unverifiable entr(ies) that no finding matched: " + ($stale -join ', ') +
               ". The construct they excuse is gone, so the excuse must go with it in the same commit - " +
               "an allowance nothing exercises silently re-permits whatever next matches it.")
    }
}

function Assert-PackageSizeWithinCeiling {
    param(
        [Parameter(Mandatory)][string]$PackageDir
    )
    if (-not (Test-Path -LiteralPath $PackageDir)) {
        throw "package size: no package directory at $PackageDir - the ceiling gate has nothing to measure"
    }

    # .snupkg is deliberately NOT ceilinged: symbols are not the shipped consumer payload, and their size
    # tracks debug-info settings rather than what a consumer downloads. They are printed, not gated.
    $packages = @(Get-ChildItem -LiteralPath $PackageDir -File -Filter '*.nupkg')
    if ($packages.Count -eq 0) {
        throw ("package size: not one .nupkg under $PackageDir. A ceiling check over an empty set passes " +
               "by looking at nothing, which is the failure mode this guard exists to deny - run " +
               "dotnet pack into this directory first.")
    }

    $failures = @()
    $matched = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)

    foreach ($id in $script:PackageSizeCeilingsKb.Keys) {
        # <id>.<version>.nupkg, where the version starts with a digit - so DwarfMapper's pattern cannot
        # also swallow DwarfMapper.Testing's package and report the wrong file's size against the wrong
        # ceiling. The version itself is not pinned here; Directory.Build.props owns it, CI overrides it.
        $hits = @($packages | Where-Object {
            $_.Name -like "$id.*.nupkg" -and
            $_.Name.Substring($id.Length + 1, 1) -match '^[0-9]$'
        })
        if ($hits.Count -eq 0) {
            # The vacuity guard the allocation pins taught: a renamed or no-longer-produced package must
            # FAIL the gate, never silently fall out of it.
            $failures += ("package size: '$id' has a ceiling of $($script:PackageSizeCeilingsKb[$id]) KB " +
                          "but no $id.<version>.nupkg was produced into $PackageDir - the gate cannot see " +
                          "it. Either the package stopped shipping (delete the ceiling in the same commit, " +
                          "with the reason) or the pack step is broken.")
            continue
        }
        if ($hits.Count -gt 1) {
            $failures += ("package size: $($hits.Count) packages match $id.<version>.nupkg in " +
                          "$PackageDir (" + (($hits | ForEach-Object { $_.Name }) -join ', ') + "). Pack " +
                          "into a clean directory - the gate must not have to guess which one ships.")
            continue
        }

        $file = $hits[0]
        [void]$matched.Add($file.Name)
        $ceiling = [int]$script:PackageSizeCeilingsKb[$id]
        $kb = [int][math]::Floor($file.Length / 1024)
        if ($kb -gt $ceiling) {
            $failures += ("package size: $($file.Name) is $kb KB ($($file.Length) bytes), above the " +
                          "measured ceiling $ceiling KB. Exact-ceiling protocol (invariant R1): if the " +
                          "growth is intended, re-measure and raise PackageSizeCeilingsKb in " +
                          "scripts/gate-checks.ps1 IN THIS COMMIT, with the new measurement's date, SDK " +
                          "and commit in the comment above it. If it is NOT intended, something started " +
                          "shipping that should not - list the package with unzip -l and find it.")
        }
        else {
            Write-Host "   package size: $($file.Name) $kb KB <= ceiling $ceiling KB ($($file.Length) bytes)" -ForegroundColor DarkGray
        }
    }

    # A newly shipped package must not slip in unceilinged. Populations of ten or fewer stay exactly
    # pinned (the house rule), and the shipped-package population is two.
    $unpinned = @($packages | Where-Object { -not $matched.Contains($_.Name) })
    if ($unpinned.Count -gt 0) {
        $failures += ("package size: " + $unpinned.Count + " packed .nupkg(s) have no ceiling (" +
                      (($unpinned | ForEach-Object { $_.Name }) -join ', ') + "). A newly shipped package " +
                      "must arrive WITH its measured ceiling in the same commit, or the ratchet covers a " +
                      "shrinking fraction of what ships while staying green.")
    }

    foreach ($sym in @(Get-ChildItem -LiteralPath $PackageDir -File -Filter '*.snupkg')) {
        Write-Host "   package size: $($sym.Name) $([int][math]::Floor($sym.Length / 1024)) KB (symbols - informational, not gated)" -ForegroundColor DarkGray
    }

    if ($failures.Count -gt 0) {
        throw ($failures -join [Environment]::NewLine)
    }
}

# ─────────────────────────────────────────────────────────────────────────────────────────────────────
# The Stryker dashboard upload payload. The dashboard refuses a large body with HTTP 413, and from the
# round-31 merge on the generator and pipeline legs both did: their reports had reached ~10.5-10.9 MB.
# Measured on four local reports, ~90 % of that is `testFiles` - every test in the solution, with full
# display names (the theory rows embed their C# source arguments) - while the mutants reference only a
# few hundred to ~1,500 of the ~8,300 tests. The dashboard renders a test only where a mutant names it
# (killedBy / coveredBy), so dropping the unreferenced ones loses nothing it shows: 10.5 MB -> 4.7 MB on
# the largest. `files` (source and every mutant, whatever its status) is passed through untouched.
# Refuses an empty population, for the same reason "Assert the run was not vacuous" does.
# CORRECTED 2026-10-26: CI's reports were not those local ones. The CI legs ran with two tests failing
# Stryker's initial run (no ilverify), which gives every static mutant an explicit `coveredBy` list of all
# ~7,040 tests: the 2026-10-16 pipeline report was 119 MB, 108.7 MB of it those lists, so every test counted
# as referenced and this kept 7,042 of 7,042. The dashboard refused that at 116 MB and accepted 87.8 MB the
# same night, so its limit is not ~10 MB either. The fix is upstream (ci.yml installs ilverify and breaks on
# an initial failure); this function is unchanged.
function Write-DashboardReport {
    param(
        [Parameter(Mandatory)] [string] $Report,
        [Parameter(Mandatory)] [string] $Out
    )

    $json = Get-Content -Raw -LiteralPath $Report | ConvertFrom-Json -AsHashtable -Depth 100
    if (-not $json.ContainsKey('files') -or $json['files'].Count -eq 0) {
        throw "dashboard report: '$Report' has no files - refusing to publish a score over an empty population."
    }

    $referenced = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    $mutants = 0
    foreach ($file in $json['files'].Values) {
        foreach ($m in @($file['mutants'])) {
            $mutants++
            foreach ($id in @($m['killedBy']) + @($m['coveredBy'])) {
                if ($id) { [void]$referenced.Add([string]$id) }
            }
        }
    }

    $total = 0; $kept = 0
    if ($json.ContainsKey('testFiles')) {
        $slim = [ordered]@{}
        foreach ($key in $json['testFiles'].Keys) {
            $testFile = $json['testFiles'][$key]
            $all = @($testFile['tests'])
            $total += $all.Count
            $keep = @($all | Where-Object { $referenced.Contains([string]$_['id']) })
            if ($keep.Count -gt 0) {
                $testFile['tests'] = $keep
                $slim[$key] = $testFile
                $kept += $keep.Count
            }
        }
        $json['testFiles'] = $slim
    }

    $text = ConvertTo-Json -InputObject $json -Depth 100 -Compress
    [System.IO.File]::WriteAllText($Out, $text, [System.Text.UTF8Encoding]::new($false))
    '{0} -> {1} bytes; kept {2} of {3} tests (the ones a mutant references); {4} mutants passed through' -f `
        (Get-Item -LiteralPath $Report).Length, (Get-Item -LiteralPath $Out).Length, $kept, $total, $mutants
}

# ─────────────────────────────────────────────────────────────────────────────────────────────────────
# The warning codes a build raised in ONE project, for scripts/nowarn-audit.ps1. The audit clears NoWarn
# with a GLOBAL property (-p:NoWarn=), and a global property reaches every ProjectReference as well, so the
# output also holds the referenced projects' warnings. Counting all of them credited DwarfMapper.Testing's
# own CA5394 (System.Random in ObjectFactoryV2) to Benchmarks, Conformance and Gallery, whose CA5394
# suppressed nothing (round 34). MSBuild ends every warning line with the project it belongs to, in
# brackets, the location-less `CSC : warning ...` ones included; only this project's lines count.
function Get-OwnWarningCodes {
    param(
        [Parameter(Mandatory)] [AllowEmptyString()] [string] $BuildOutput,
        [Parameter(Mandatory)] [string] $Project
    )

    $mine = [regex]::Escape($Project)
    @([regex]::Matches($BuildOutput, "(?im)\bwarning\s+([A-Z]+[0-9]+):[^\r\n]*\[$mine\]\s*$") |
        ForEach-Object { $_.Groups[1].Value.ToUpperInvariant() } |
        Select-Object -Unique)
}

# ─────────────────────────────────────────────────────────────────────────────────────────────────────
# The target frameworks a project file declares (TargetFramework and TargetFrameworks, split on ';'), and the
# ones among them that an SDK of major version -SdkMajor cannot build, for scripts/nowarn-audit.ps1 (round 35
# T23). The audit builds every project from the repository root, where global.json pins the SDK; a net11.0
# project there (samples/DwarfMapper.Unions, benchmarks/DwarfMapper.UnionBenchmarks) fails with NETSDK1045
# before a single analyzer runs, so every code it declares would read as stale and fail the audit for a reason
# that has nothing to do with suppressions. The audit skips such a project and the net11 job audits it, with an
# SDK that builds it. Only a netN.M name can be newer: netstandard2.0, net48 or an inherited (empty) framework
# never is.
function Get-DeclaredFrameworks {
    param([Parameter(Mandatory)] [AllowEmptyString()] [string] $ProjectText)

    $xml = [xml]$ProjectText
    @($xml.SelectNodes('//*[local-name()="TargetFramework" or local-name()="TargetFrameworks"]') |
        ForEach-Object { $_.InnerText -split ';' } |
        ForEach-Object { $_.Trim() } |
        Where-Object { $_ } |
        Select-Object -Unique)
}

function Get-FrameworksNewerThanSdk {
    param(
        # AllowNull as well: a function that returns no frameworks hands its caller $null, not an empty array.
        [Parameter(Mandatory)] [AllowNull()] [AllowEmptyCollection()] [string[]] $Frameworks,
        [Parameter(Mandatory)] [int] $SdkMajor
    )

    @($Frameworks | Where-Object { $_ -match '^net(\d+)\.\d+$' -and [int]$Matches[1] -gt $SdkMajor })
}

# ─────────────────────────────────────────────────────────────────────────────────────────────────────
# The upload itself, sent once more when the dashboard gave no answer about the report. On 2026-10-27
# the first nightly on round 33's code measured and gated all six legs, and two still went red here: the
# dashboard answered the runtime and codefixes PUTs (09:09:41 and 09:09:59 UTC) with HTTP 504 four
# minutes later, while the uploads at 09:08 and 09:28 went through. A 5xx, or no status at all (curl
# writes 000 when the connection fails), says nothing about the request, so it is sent again after a
# pause. A 4xx is the dashboard's answer about the request - the key, the project name, the size (413) -
# and the same request cannot get a different one, so it fails at once. One retry, not a loop: a
# dashboard down for longer fails the leg as before, and the next nightly publishes. PUT replaces the
# module's report, so a second send of a report the first one delivered after all changes nothing.
# -Send and -Pause are the transport and the clock, injectable so a battery can drive the policy with
# neither (DashboardUploadTests); -Send returns the HTTP status and leaves the body in -Response.
function Send-DashboardReport {
    param(
        [Parameter(Mandatory)] [string] $Url,
        [Parameter(Mandatory)] [string] $Payload,
        [Parameter(Mandatory)] [string] $Response,
        [int] $RetryDelaySeconds = 120,
        [scriptblock] $Send = {
            param($url, $payload, $response)
            # A failed connection is curl exiting non-zero with 000 written, which is exactly the answer the policy
            # below retries. With PowerShell's native-command preference on, that exit would throw first.
            $PSNativeCommandUseErrorActionPreference = $false
            curl -sS -o $response -w '%{http_code}' -X PUT $url `
                -H 'Content-Type: application/json' `
                -H "X-Api-Key: $env:STRYKER_DASHBOARD_API_KEY" `
                --data-binary "@$payload"
        },
        [scriptblock] $Pause = { param($seconds) Start-Sleep -Seconds $seconds }
    )

    $attempt = 1
    $status = ([string](& $Send $Url $Payload $Response)).Trim()
    if (Test-Path -LiteralPath $Response) { Get-Content -Raw -LiteralPath $Response }
    if ($status -match '^(5\d\d|000)$') {
        "dashboard: HTTP $status, which says nothing about the report - sending it again in $RetryDelaySeconds s"
        & $Pause $RetryDelaySeconds
        $attempt = 2
        $status = ([string](& $Send $Url $Payload $Response)).Trim()
        if (Test-Path -LiteralPath $Response) { Get-Content -Raw -LiteralPath $Response }
    }
    if ($status -ne '200' -and $status -ne '201') {
        throw "dashboard upload: HTTP $status after $attempt attempt(s)."
    }
    "dashboard: HTTP $status (attempt $attempt)"
}

# ─────────────────────────────────────────────────────────────────────────────────────────────────────
# zizmor's report read as a gate (actions-security.yml). The job was authored in reporting mode: findings
# could not fail it until the owner had triaged the first run's (the baseline). Every run read for the flip,
# six on master and PR #11 on 2026-10-27, reported none, so the baseline was empty, and since round 34 an
# open finding fails the job. A finding suppressed in the workflow's own text (`# zizmor: ignore[rule]`)
# carries a SARIF suppression and does not count: that decision is in the diff where review sees it. No
# report, an empty one, one with no runs, or a run with no results array (SARIF's way of saying the tool
# produced none) fails too, because no analysis is not no findings. Each open finding is printed as an
# error annotation on its file and line before the throw (ZizmorGateTests).
# ─────────────────────────────────────────────────────────────────────────────────────────────────────
function Assert-ZizmorReportClean {
    param([Parameter(Mandatory)] [string] $Path)

    if (-not (Test-Path -LiteralPath $Path)) {
        throw "zizmor: no report was written, so no finding count means anything."
    }
    $text = Get-Content -Raw -LiteralPath $Path
    if ([string]::IsNullOrWhiteSpace($text)) {
        throw "zizmor: the report is empty, so no finding count means anything."
    }
    $runs = @(($text | ConvertFrom-Json).runs | Where-Object { $null -ne $_ })
    if ($runs.Count -eq 0) {
        throw "zizmor: the report has no runs, so the tool analysed nothing and no finding count means anything."
    }
    if (@($runs | Where-Object { $null -eq $_.results }).Count) {
        throw "zizmor: a run in the report has no results array, which SARIF reserves for a tool that produced none."
    }

    $results = @($runs | ForEach-Object { $_.results })
    $open = @($results | Where-Object { -not $_.suppressions })
    foreach ($finding in $open) {
        $at = $finding.locations[0].physicalLocation
        "::error file=$($at.artifactLocation.uri),line=$($at.region.startLine)::zizmor $($finding.ruleId): $($finding.message.text)"
    }
    "zizmor findings: $($open.Count) open, $($results.Count - $open.Count) suppressed in source"
    if ($open.Count) {
        throw "zizmor: $($open.Count) open finding(s). Fix each one, or suppress it in the workflow's text with '# zizmor: ignore[<rule>]' and the reason beside it."
    }
}
