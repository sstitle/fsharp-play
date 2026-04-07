// Monadic I/O with Railway Oriented Programming
//
// We compose two monads:
//   Async<'a>              — deferred, non-blocking I/O
//   Result<'ok, 'err>      — success or failure with short-circuit propagation
//
// Their product:
//   AsyncResult<'ok, 'err> = Async<Result<'ok, 'err>>
//
// gives us async I/O that can fail, threaded through a clean pipeline
// where the first failure skips all remaining steps automatically.

open System
open System.IO

// ── Error type ────────────────────────────────────────────────────────────────

type AppError =
    | FileNotFound of path: string
    | ParseError of line: string * reason: string
    | WriteError of path: string * reason: string

// ── AsyncResult monad ─────────────────────────────────────────────────────────

type AsyncResult<'ok, 'err> = Async<Result<'ok, 'err>>

type AsyncResultBuilder() =
    member _.Return(x) : AsyncResult<'ok, 'err> =
        async { return Ok x }

    member _.ReturnFrom(x: AsyncResult<'ok, 'err>) = x

    // Bind is the core: if the current step is Ok, feed its value into the next
    // step; if it's Error, skip every remaining step and propagate the error.
    member _.Bind(x: AsyncResult<'a, 'err>, f: 'a -> AsyncResult<'b, 'err>) : AsyncResult<'b, 'err> =
        async {
            let! result = x

            match result with
            | Ok value -> return! f value
            | Error e -> return Error e
        }

    member _.Zero() : AsyncResult<unit, 'err> =
        async { return Ok() }

let asyncResult = AsyncResultBuilder()

// ── Lifting helpers ───────────────────────────────────────────────────────────

// Lift a plain Result into AsyncResult (pure computation → effectful world)
let ofResult (r: Result<'a, 'err>) : AsyncResult<'a, 'err> =
    async { return r }

// Run an Async that might throw, catching exceptions into domain errors
let tryAsync (onExn: exn -> 'err) (a: Async<'a>) : AsyncResult<'a, 'err> =
    async {
        try
            let! value = a
            return Ok value
        with ex ->
            return Error(onExn ex)
    }

// ── Domain ────────────────────────────────────────────────────────────────────

type User = { Name: string; Email: string; Score: int }

// ── Pure validation steps (Result, no I/O) ────────────────────────────────────

let parseLine (line: string) : Result<User, AppError> =
    let parts = line.Split(',')

    if parts.Length <> 3 then
        Error(ParseError(line, "expected 3 comma-separated fields"))
    else
        match Int32.TryParse(parts[2].Trim()) with
        | false, _ -> Error(ParseError(line, $"'{parts[2].Trim()}' is not an integer"))
        | true, score ->
            Ok
                { Name = parts[0].Trim()
                  Email = parts[1].Trim()
                  Score = score }

// ── Effectful I/O steps (AsyncResult, can fail) ───────────────────────────────

let readLines (path: string) : AsyncResult<string array, AppError> =
    tryAsync (fun _ -> FileNotFound path) (async { return File.ReadAllLines(path) })

let writeLines (path: string) (lines: string seq) : AsyncResult<unit, AppError> =
    tryAsync (fun ex -> WriteError(path, ex.Message)) (async { File.WriteAllLines(path, lines) })

// ── Pipeline ──────────────────────────────────────────────────────────────────
//
// Pure steps (parseLine, filter, sort) and effectful steps (readLines,
// writeLines) live side by side. The CE syntax with let! / do! makes the
// sequencing look imperative while the monad handles all the error wiring.

let pipeline inputPath outputPath =
    asyncResult {
        // I/O — error here stops the whole pipeline
        let! lines = readLines inputPath
        printfn "Read %d lines from %s" lines.Length inputPath

        // Pure — parse each non-blank, non-comment line
        let parsed =
            lines
            |> Array.filter (fun l -> l.Trim() <> "" && not (l.StartsWith("#")))
            |> Array.map parseLine

        // Log parse warnings inline; keep the goods
        let users =
            parsed
            |> Array.choose (function
                | Ok u -> Some u
                | Error(ParseError(line, reason)) ->
                    printfn "  [warn] skipping %A — %s" line reason
                    None
                | _ -> None)

        // Pure — filter and rank
        let topUsers =
            users |> Array.filter (fun u -> u.Score >= 50) |> Array.sortByDescending _.Score

        // Pure — format
        let output =
            [| yield "# top users (score >= 50)"
               for u in topUsers do
                   yield $"{u.Name},{u.Email},{u.Score}" |]

        // I/O — error here also stops the pipeline
        do! writeLines outputPath output
        printfn "Wrote %d users to %s" topUsers.Length outputPath

        return topUsers
    }

// ── Demo ──────────────────────────────────────────────────────────────────────

let inputPath = Path.GetTempFileName()
let outputPath = Path.GetTempFileName()

File.WriteAllLines(
    inputPath,
    [| "# users.csv"
       "Alice,  alice@example.com, 90"
       "Bob,    bob@example.com,   45"  // below threshold — filtered out
       "Carol,  carol@example.com, 75"
       "Dave,   dave@example.com,  50"
       "bad-line-no-commas"             // parse error — skipped with warning
       "Eve,    eve@example.com,   NaN" // parse error — skipped with warning
    |]
)

printfn "\n=== Happy path ==="

match pipeline inputPath outputPath |> Async.RunSynchronously with
| Ok users ->
    printfn "\nTop users:"
    users |> Array.iter (fun u -> printfn "  %-10s score=%d" u.Name u.Score)
| Error e ->
    printfn "Pipeline failed: %A" e

printfn "\n=== Missing file (error short-circuits remaining steps) ==="

match pipeline "/no/such/file.csv" outputPath |> Async.RunSynchronously with
| Ok _ -> printfn "Should not reach here"
| Error(FileNotFound path) -> printfn "Caught: file not found — %s" path
| Error e -> printfn "Caught: %A" e

File.Delete(inputPath)
File.Delete(outputPath)
