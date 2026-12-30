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

# ─────────────────────────────────────────────────────────────────────────────────────────────────────
# Is a finished run to be started again? "rerun: ..." only where everything in it that is not green is a
# job GitHub found no machine for: it gives such a job up after about a quarter of an hour and records it as
# cancelled, without a runner and without a step. Anything else that is not green leaves the run as it is,
# whatever stands beside it, because somebody has to read it. $Jobs are the jobs of one attempt as the API
# gives them; the caller asks only about runs that ended in a failure, which one a person cancelled does not.
# ─────────────────────────────────────────────────────────────────────────────────────────────────────
function Get-RerunVerdict {
    param([Parameter(Mandatory)] [AllowEmptyCollection()] [object[]] $Jobs, [Parameter(Mandatory)] [int] $Attempt, [int] $MaxAttempts = 4)

    if ($Jobs.Count -eq 0) { return 'leave: the run has no jobs to judge' }
    $open = @($Jobs | Where-Object { $_.conclusion -notin 'success', 'skipped' })
    if ($open.Count -eq 0) { return 'leave: every job is green' }
    foreach ($job in $open) {
        $begun = @($job.steps | Where-Object { $null -ne $_ }).Count -gt 0 -or -not [string]::IsNullOrEmpty($job.runner_name)
        if ($begun -or $job.conclusion -ne 'cancelled') { return "leave: $($job.name) ended with $($job.conclusion)" }
    }
    if ($Attempt -ge $MaxAttempts) { return "leave: attempt $Attempt was the last one" }
    "rerun: no machine was found for $(@($open | ForEach-Object { $_.name }) -join ', ')"
}

# ─────────────────────────────────────────────────────────────────────────────────────────────────────
# The benchmark history after the step that compares: the newest night in it has to be this commit's. The
# comparing action writes the history before it raises an alert, so an alert leaves it in order and an action
# that stopped does not. That step may fail without failing its job; this is what makes the difference.
# ─────────────────────────────────────────────────────────────────────────────────────────────────────
function Assert-BenchHistoryHolds {
    param([Parameter(Mandatory)] [string] $Path, [Parameter(Mandatory)] [string] $Commit)

    $didNotRun = 'Read the step before this one: it may fail, so nothing else says that the comparison did not run.'
    if (-not (Test-Path -LiteralPath $Path)) { throw "no history was written. $didNotRun" }
    $entries = (Get-Content -Raw -LiteralPath $Path | ConvertFrom-Json).entries
    $nights = @($entries.PSObject.Properties | ForEach-Object { $_.Value } | ForEach-Object { $_.commit.id })
    if ($nights.Count -eq 0) { throw "the history has no night in it. $didNotRun" }
    if ($nights[-1] -ne $Commit) { throw "the newest night in the history is $($nights[-1]), not $Commit. $didNotRun" }
    $before = @($nights | Where-Object { $_ -ne $Commit })
    $count = "the history holds $($nights.Count) night$(if ($nights.Count -ne 1) { 's' })"
    if ($before.Count -eq 0) { return "$count; $Commit is the first, so there was nothing to compare it with" }
    "$count; $Commit was compared with $($before[-1])"
}
