using System;
using System.Collections.Generic;
using System.IO;

namespace KatamariReroll.Import;

/// The US PS2 disc stages of the build. Each reads the player's disc and the
/// Unity dump (cs/) and writes what csgame/Host/UsMode loads:
///
///   us/text/        English text overrides (UsText)
///   us/placements/  MAS8 and Eternal 2 prop edits (UsPlacements)
///   us/textures/    "over 10 cm" sign lettering (UsTextures)
///   us/voices/      pickup voices (UsVoices)
///   us/films/       the English film dub over REROLL's films (UsFilms)
public sealed class UsImport
{
    public static readonly string[] Stages = { "text", "placements", "textures", "voices", "films" };

    readonly UsDisc disc;
    readonly string dumpRoot, outRoot;
    public Action<string> Log = Console.WriteLine;
    /// Stage name and fraction done.
    public Action<string, double> Progress;
    /// REROLL's StreamingAssets/Movies, for the "films" stage.
    public string RerollMovies;
    /// REROLL's katamari_Data, for a graph-only Unity dump (UnitySideReader).
    public string RerollData;
    /// Some prop edits were left out: this copy's mission data isn't REROLL's own (UsPlacements.Skipped).
    public bool PlacementsSkipped { get; private set; }

    public UsImport(UsDisc disc, string dumpRoot, string outRoot)
    {
        this.disc = disc;
        this.dumpRoot = dumpRoot;
        this.outRoot = outRoot;
    }

    /// Checks the disc is the known US release before any stage reads it.
    public void Verify()
    {
        foreach (var (name, expected) in Expected)
        {
            if (!disc.Has(name)) throw new InvalidDataException($"The disc has no {name}; is it the US Katamari Damacy disc?");
            if (disc.Sha256(name) != expected) throw new InvalidDataException($"{name} doesn't match the US Katamari Damacy disc (SLUS-21008). {Damaged}");
        }
    }

    /// Setup knew the disc by its small files: a big one that differs has read errors, or its image was cut short.
    internal const string Damaged = "The disc or its image seems to be damaged or incomplete.";

    /// SHA-256 of the US disc files the stages read (the user's own disc, 2026-11-16).
    public static readonly Dictionary<string, string> Expected = new()
    {
        ["SLUS_210.08"] = "27b1b166a39aa428ccfe855d89b2415a292e58904a92711713be847bcc34188a",
        ["FILE_01.BIN"] = "e82b40ab8b1222a78b52ff2d0f0039e3f5e88b1dd2d81ca33735bd81ad17b4f3",
    };

    public void Run(IEnumerable<string> only = null) { foreach (var stage in only ?? Stages) RunStage(stage); }

    public void RunStage(string stage)
    {
        Progress?.Invoke(stage, 0);
        var dir = Path.Combine(outRoot, stage);
        switch (stage)
        {
            case "text": new UsText { Log = Log }.Run(disc, dumpRoot, dir); break;
            case "placements":
                var placements = new UsPlacements { Log = Log, RerollData = RerollData };
                placements.Run(disc, dumpRoot, dir);
                PlacementsSkipped = placements.Skipped.Count > 0;
                break;
            case "textures": new UsTextures { Log = Log, RerollData = RerollData }.Run(disc, dumpRoot, dir); break;
            case "voices": new UsVoices { Log = Log }.Run(disc, dir); break;
            case "films":
                if (RerollMovies == null) throw new InvalidOperationException("The films stage needs REROLL's Movies folder");
                new UsFilms { Log = Log, RerollMovies = RerollMovies, Progress = f => Progress?.Invoke(stage, f) }.Run(disc, dir);
                break;
            default: throw new ArgumentException("Unknown US stage " + stage);
        }
        Progress?.Invoke(stage, 1);
    }
}
