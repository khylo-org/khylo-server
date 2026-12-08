using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Khylo.Api.Extensions;
using Khylo.Common.Configuration;
using Khylo.Controller.Dvd;
using Khylo.Controller.Entities;
using Khylo.Controller.Library;
using Khylo.Controller.MediaEncoding;
using Khylo.Model.Dto;
using Khylo.Model.Entities;
using Khylo.Model.MediaInfo;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Khylo.Api.Controllers;

/// <summary>
/// A DVD's own menu, read from the disc: its titles, chapters, languages and the picture from its menu. Every app
/// builds the same Play / Scenes / Audio and Subtitles / Extras screen from this.
/// </summary>
[Route("Khylo/Disc")]
[Authorize]
public class KhyloDiscController : BaseKhyloApiController
{
    private readonly ILibraryManager _libraryManager;
    private readonly IUserManager _userManager;
    private readonly IMediaEncoder _mediaEncoder;
    private readonly IApplicationPaths _paths;

    /// <summary>
    /// Initializes a new instance of the <see cref="KhyloDiscController"/> class.
    /// </summary>
    /// <param name="libraryManager">The library.</param>
    /// <param name="userManager">The users.</param>
    /// <param name="mediaEncoder">The encoder.</param>
    /// <param name="paths">The application paths.</param>
    public KhyloDiscController(ILibraryManager libraryManager, IUserManager userManager, IMediaEncoder mediaEncoder, IApplicationPaths paths)
    {
        _libraryManager = libraryManager;
        _userManager = userManager;
        _mediaEncoder = mediaEncoder;
        _paths = paths;
    }

    /// <summary>
    /// Gets what a disc holds.
    /// </summary>
    /// <param name="itemId">The disc's item.</param>
    /// <response code="200">The disc's menu.</response>
    /// <response code="404">Not a disc, or not found.</response>
    /// <returns>The disc's titles and tracks.</returns>
    [HttpGet("{itemId:guid}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult<DiscInfo> Get([FromRoute, Required] Guid itemId)
    {
        var video = FindDisc(itemId);
        if (video is null)
        {
            return NotFound();
        }

        var disc = DvdDisc.TryOpen(video.Path);
        if (disc?.MainTitle is null)
        {
            return NotFound();
        }

        var main = disc.MainTitle;
        var info = new DiscInfo
        {
            IsScrambled = disc.IsScrambled,
            HasMenuImage = disc.MenuVobs.Count > 0,
            HasOriginalMenu = !disc.IsScrambled && disc.HasMenus,
            MainTitle = main.Number,
            Titles = disc.Titles
                .Where(t => t.Number == main.Number || t.Seconds >= 60)
                .Select(t => new DiscTitle
                {
                    Number = t.Number,
                    IsMain = t.Number == main.Number,
                    MediaSourceId = t.Number == main.Number ? video.Id.ToString("N", CultureInfo.InvariantCulture) : DvdPlayback.TitleSourceId(video.Id, t.Number),
                    Seconds = t.Seconds,
                    RunTimeTicks = TimeSpan.FromSeconds(t.Seconds).Ticks,
                    Width = t.Width,
                    Height = t.Height,
                    IsWidescreen = t.IsWidescreen,
                    Chapters = t.Chapters.Select(c => new DiscChapter
                    {
                        Number = c.Number,
                        StartSeconds = c.StartSeconds,
                        StartPositionTicks = TimeSpan.FromSeconds(c.StartSeconds).Ticks
                    }).ToArray(),
                    Audio = t.Audio.Select(a => new DiscAudio { Index = a.Index, Codec = a.Codec, Channels = a.Channels, Language = a.Language, LanguageName = a.LanguageName, Note = a.Note }).ToArray(),
                    Subtitles = t.Subtitles.Select(s => new DiscSubtitle { Index = s.Index, Language = s.Language, LanguageName = s.LanguageName, Note = s.Note }).ToArray()
                })
                .ToArray()
        };

        return info;
    }

    /// <summary>
    /// Gets a picture from the disc: its menu, or a frame of one of its titles.
    /// </summary>
    /// <param name="itemId">The disc's item.</param>
    /// <param name="menu">Take the picture from the disc's menu.</param>
    /// <param name="title">The title (default: the main feature).</param>
    /// <param name="seconds">How far into the title.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <response code="200">A JPEG picture.</response>
    /// <response code="404">Not a disc, or no picture could be made.</response>
    /// <returns>The picture.</returns>
    [HttpGet("{itemId:guid}/Image")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult> GetImage(
        [FromRoute, Required] Guid itemId,
        [FromQuery] bool menu = false,
        [FromQuery] int? title = null,
        [FromQuery] double seconds = 10,
        CancellationToken cancellationToken = default)
    {
        var video = FindDisc(itemId);
        if (video is null)
        {
            return NotFound();
        }

        var disc = DvdDisc.TryOpen(video.Path);
        if (disc?.MainTitle is null || disc.IsScrambled)
        {
            return NotFound();
        }

        var source = new MediaSourceInfo
        {
            Id = menu ? DvdPlayback.MenuSourceId(video.Id) : (title is null || title == disc.MainTitle.Number ? video.Id.ToString("N", CultureInfo.InvariantCulture) : DvdPlayback.TitleSourceId(video.Id, title.Value)),
            Path = video.Path,
            Protocol = MediaProtocol.File,
            VideoType = video.VideoType,
            IsoType = video.IsoType
        };

        var chosen = menu ? null : DvdPlayback.GetTitle(disc, source.Id);
        if (!menu && chosen is null)
        {
            return NotFound();
        }

        // Whole seconds are plenty for a thumbnail, and keep the cache from filling with near-duplicates
        var at = menu ? 1 : Math.Clamp(Math.Floor(seconds), 0, Math.Max(0, (chosen?.Seconds ?? 1) - 2));
        var cache = Path.Combine(_paths.CachePath, "khylo-disc", string.Create(CultureInfo.InvariantCulture, $"{DvdPlayback.CacheKey(source)}_{at}.jpg"));
        if (!System.IO.File.Exists(cache))
        {
            try
            {
                var temp = await _mediaEncoder.ExtractVideoImage(video.Path, "mpeg", source, new MediaStream { Type = MediaStreamType.Video }, null, TimeSpan.FromSeconds(at), cancellationToken).ConfigureAwait(false);
                Directory.CreateDirectory(Path.GetDirectoryName(cache)!);
                System.IO.File.Copy(temp, cache, true);
                System.IO.File.Delete(temp);
            }
            catch (Exception)
            {
                return NotFound();
            }
        }

        Response.Headers.CacheControl = "private, max-age=86400";
        return PhysicalFile(cache, "image/jpeg");
    }

    /// <summary>
    /// Starts the disc's own menu. The server plays the disc's part; the app shows the video, moves the highlight and
    /// says which button was pressed.
    /// </summary>
    /// <param name="itemId">The disc's item.</param>
    /// <param name="language">The two-letter language wanted, for discs with menus in several.</param>
    /// <response code="200">The menu to show.</response>
    /// <response code="404">Not a disc, or it has no menu that works.</response>
    /// <returns>The menu.</returns>
    [HttpPost("{itemId:guid}/Menu/Start")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult<DvdMenuStep> StartMenu([FromRoute, Required] Guid itemId, [FromQuery] string? language = null)
    {
        var step = OpenDisc(itemId) is { } disc ? DvdMenuPlayer.Start(disc, language) : null;
        return step is null ? NotFound() : step;
    }

    /// <summary>
    /// Presses a button in the disc's own menu.
    /// </summary>
    /// <param name="itemId">The disc's item.</param>
    /// <param name="request">The button.</param>
    /// <response code="200">What follows.</response>
    /// <response code="204">The disc stops.</response>
    /// <response code="404">Not a disc.</response>
    /// <returns>What to show or play.</returns>
    [HttpPost("{itemId:guid}/Menu/Press")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult<DvdMenuStep> PressMenuButton([FromRoute, Required] Guid itemId, [FromBody, Required] DiscMenuRequest request)
        => Answer(itemId, disc => DvdMenuPlayer.Press(disc, request.State, request.Page, request.Button));

    /// <summary>
    /// Goes on when a piece of the disc's own menu, or something it played, has ended.
    /// </summary>
    /// <param name="itemId">The disc's item.</param>
    /// <param name="request">The state.</param>
    /// <response code="200">What follows.</response>
    /// <response code="204">The disc stops.</response>
    /// <response code="404">Not a disc.</response>
    /// <returns>What to show or play.</returns>
    [HttpPost("{itemId:guid}/Menu/Next")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult<DvdMenuStep> NextMenu([FromRoute, Required] Guid itemId, [FromBody, Required] DiscMenuRequest request)
        => Answer(itemId, disc => DvdMenuPlayer.Next(disc, request.State));

    /// <summary>
    /// Opens the disc's main menu from anywhere in its menus.
    /// </summary>
    /// <param name="itemId">The disc's item.</param>
    /// <param name="request">The state.</param>
    /// <response code="200">The main menu.</response>
    /// <response code="204">There is no main menu.</response>
    /// <response code="404">Not a disc.</response>
    /// <returns>What to show.</returns>
    [HttpPost("{itemId:guid}/Menu/Root")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult<DvdMenuStep> RootMenu([FromRoute, Required] Guid itemId, [FromBody, Required] DiscMenuRequest request)
        => Answer(itemId, disc => DvdMenuPlayer.Root(disc, request.State));

    /// <summary>
    /// Gets the picture that goes over the disc's own menu, with a button highlighted.
    /// </summary>
    /// <param name="itemId">The disc's item.</param>
    /// <param name="cell">The piece of menu video.</param>
    /// <param name="page">The page of buttons, from 0.</param>
    /// <param name="button">The button, from 1 (0 for none).</param>
    /// <param name="pressed">Whether the button is being pressed.</param>
    /// <response code="200">A see-through PNG the size of the menu.</response>
    /// <response code="404">No such menu.</response>
    /// <returns>The picture.</returns>
    [HttpGet("{itemId:guid}/Menu/Overlay")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult GetMenuOverlay(
        [FromRoute, Required] Guid itemId,
        [FromQuery, Required] string cell,
        [FromQuery] int page = 0,
        [FromQuery] int button = 0,
        [FromQuery] bool pressed = false)
    {
        var picture = OpenDisc(itemId) is { } disc ? DvdMenuPlayer.GetOverlay(disc, cell, page, button, pressed) : null;
        if (picture is null)
        {
            return NotFound();
        }

        Response.Headers.CacheControl = "private, max-age=86400";
        return File(picture, "image/png");
    }

    /// <summary>
    /// Gets a piece of the disc's own menu: its picture, or its video with sound.
    /// </summary>
    /// <param name="itemId">The disc's item.</param>
    /// <param name="cell">The piece of menu video.</param>
    /// <param name="still">True for just the picture.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <response code="200">A JPEG picture or an MP4 video.</response>
    /// <response code="404">No such menu, or it couldn't be made.</response>
    /// <returns>The picture or video.</returns>
    [HttpGet("{itemId:guid}/Menu/Video")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult> GetMenuVideo(
        [FromRoute, Required] Guid itemId,
        [FromQuery, Required] string cell,
        [FromQuery] bool still = false,
        CancellationToken cancellationToken = default)
    {
        if (FindDisc(itemId) is not { } video || OpenDisc(itemId) is not { } disc)
        {
            return NotFound();
        }

        var key = DvdPlayback.CacheKey(new MediaSourceInfo { Id = video.Id.ToString("N", CultureInfo.InvariantCulture), Path = video.Path });
        var file = await DvdMenuVideo.GetAsync(_mediaEncoder.EncoderPath, Path.Combine(_paths.CachePath, "khylo-disc"), key, disc, cell, still, cancellationToken).ConfigureAwait(false);
        if (file is null)
        {
            return NotFound();
        }

        Response.Headers.CacheControl = "private, max-age=86400";
        return PhysicalFile(file, still ? "image/jpeg" : "video/mp4", true);
    }

    private ActionResult<DvdMenuStep> Answer(Guid itemId, Func<DvdDisc, DvdMenuStep?> act)
    {
        if (OpenDisc(itemId) is not { } disc)
        {
            return NotFound();
        }

        var step = act(disc);
        return step is null ? NoContent() : step;
    }

    private DvdDisc? OpenDisc(Guid itemId)
        => FindDisc(itemId) is { } video && DvdDisc.TryOpen(video.Path) is { IsScrambled: false } disc ? disc : null;

    private Video? FindDisc(Guid itemId)
    {
        var user = _userManager.GetUserById(User.GetUserId());
        var item = _libraryManager.GetItemById<BaseItem>(itemId, user);
        return item is Video video && video.IsFileProtocol && DvdPlayback.IsDvd(video.VideoType, video.IsoType) ? video : null;
    }
}
