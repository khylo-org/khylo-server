using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Khylo.Controller.Dvd;
using Xunit;

namespace Khylo.Controller.Tests.Dvd;

/// <summary>
/// Walks the menus of real discs, pressing every button. Set KHYLO_DVD_DISCS to a folder of ISO files to run it, and
/// KHYLO_DVD_REPORT to a folder for the report and highlight pictures. Without them it does nothing.
/// </summary>
public class DvdMenuCrawlTests
{
    private const int MaxMenus = 250;

    [Fact]
    public void EveryButtonOnEveryDisc_LeadsSomewhere()
    {
        var folder = Environment.GetEnvironmentVariable("KHYLO_DVD_DISCS");
        if (string.IsNullOrEmpty(folder))
        {
            return;
        }

        var report = Environment.GetEnvironmentVariable("KHYLO_DVD_REPORT");
        var withoutMenu = new List<string>();
        foreach (var path in Directory.EnumerateFiles(folder, "*.iso", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            var text = new StringBuilder();
            if (!Crawl(path, text, report))
            {
                withoutMenu.Add(path);
            }

            if (!string.IsNullOrEmpty(report))
            {
                File.WriteAllText(Path.Combine(report, Path.GetFileNameWithoutExtension(path) + ".txt"), text.ToString());
            }
        }

        Assert.Empty(withoutMenu);
    }

    private static string Describe(DvdMenuStep? step)
    {
        if (step is null)
        {
            return "STOP";
        }

        return step.Play is { } play
            ? string.Create(CultureInfo.InvariantCulture, $"PLAY title {play.Title}{(play.IsMain ? " (main)" : string.Empty)} at {play.StartSeconds:0.0} audio {play.Audio} subtitles {play.Subtitle}")
            : string.Create(CultureInfo.InvariantCulture, $"menu {step.Cell} {step.Seconds:0.0}s hold {step.HoldSeconds}{(step.Loops ? " loops" : string.Empty)} next {step.NextCell} pages {string.Join(',', step.Pages.Select(p => $"{p.Seconds:0.0}:{p.Buttons.Count}b sel{p.Selected} hl{p.Buttons.Count(b => b.HasHighlight)}"))}");
    }

    private static bool Crawl(string path, StringBuilder text, string? report)
    {
        var disc = DvdDisc.TryOpen(path);
        Assert.NotNull(disc);
        text.AppendLine(CultureInfo.InvariantCulture, $"titles: {string.Join(", ", disc.Titles.Select(t => $"{t.Number}={t.Seconds:0}s/{t.Chapters.Count}ch"))} main {disc.MainTitle?.Number}");
        if (!string.IsNullOrEmpty(report))
        {
            File.WriteAllText(Path.Combine(report, Path.GetFileNameWithoutExtension(path)[..7].Trim() + ".ffconcat"), DvdPlaylist.Write(disc.MainTitle!));
        }

        var watch = System.Diagnostics.Stopwatch.StartNew();
        var start = DvdMenuPlayer.Start(disc, "en");
        text.AppendLine(CultureInfo.InvariantCulture, $"start ({watch.ElapsedMilliseconds} ms): {Describe(start)}");
        if (start?.Cell is null)
        {
            return false;
        }

        // Menus are told apart by where they are and which buttons show; what the disc remembers would never end
        var seen = new HashSet<string> { start.Cell };
        var waiting = new Queue<DvdMenuStep>([start]);
        void Add(DvdMenuStep? step)
        {
            if (step?.Cell is not null && seen.Count < MaxMenus && seen.Add(step.Cell))
            {
                waiting.Enqueue(step);
            }
        }

        while (waiting.TryDequeue(out var menu))
        {
            text.AppendLine().AppendLine(Describe(menu));
            for (var p = 0; p < menu.Pages.Count; p++)
            {
                foreach (var button in menu.Pages[p].Buttons)
                {
                    var next = DvdMenuPlayer.Press(disc, menu.State, p, button.Number);
                    text.AppendLine(CultureInfo.InvariantCulture, $"  {p}/{button.Number}{(button.IsAutomatic ? " auto" : string.Empty)} [{button.Up} {button.Down} {button.Left} {button.Right}] -> {Describe(next)}");
                    Add(next);
                    if (next?.Play is not null && p == 0)
                    {
                        var after = DvdMenuPlayer.Next(disc, next.State);
                        text.AppendLine(CultureInfo.InvariantCulture, $"       then {Describe(after)}");
                        Add(after);
                    }
                }

                if (!string.IsNullOrEmpty(report) && p == 0 && menu.Pages[0].Buttons.Count > 0)
                {
                    var png = DvdMenuPlayer.GetOverlay(disc, menu.Cell, 0, Math.Max(1, menu.Pages[0].Selected), false);
                    Assert.NotNull(png);
                    var name = $"{Path.GetFileNameWithoutExtension(path)[..7].Trim()}_{menu.Cell}";
                    File.WriteAllBytes(Path.Combine(report, name + ".png"), png);
                    var video = DvdMenuPlayer.GetVideo(disc, menu.Cell, true);
                    Assert.NotNull(video);
                    File.WriteAllLines(Path.Combine(report, name + ".still"), DvdMenuVideo.GetArguments(video.Value, true));
                    File.WriteAllLines(Path.Combine(report, name + ".video"), DvdMenuVideo.GetArguments(DvdMenuPlayer.GetVideo(disc, menu.Cell, false)!.Value, false));
                }
            }

            if (menu.HoldSeconds >= 0 && !menu.Loops)
            {
                var next = DvdMenuPlayer.Next(disc, menu.State);
                text.AppendLine(CultureInfo.InvariantCulture, $"  end -> {Describe(next)}");
                Add(next);
            }
        }

        text.AppendLine().AppendLine(CultureInfo.InvariantCulture, $"{seen.Count} menus in {watch.ElapsedMilliseconds} ms");
        return true;
    }
}
