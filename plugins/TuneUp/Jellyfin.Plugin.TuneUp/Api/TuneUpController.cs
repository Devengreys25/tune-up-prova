using System;
using MediaBrowser.Common.Api;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.TuneUp.Api;

/// <summary>What the page asks. Administrators only: these are the server's settings.</summary>
[ApiController]
[Route("TuneUp")]
[Authorize(Policy = Policies.RequiresElevation)]
public class TuneUpController : ControllerBase
{
    private readonly TuneService _tune;
    private readonly PlayWatcher _plays;

    /// <summary>Initializes a new instance of the <see cref="TuneUpController"/> class.</summary>
    /// <param name="tune">Does the work.</param>
    /// <param name="plays">Counts why films are converted.</param>
    public TuneUpController(TuneService tune, PlayWatcher plays) => (_tune, _plays) = (tune, plays);

    /// <summary>Why films were converted, for each app.</summary>
    /// <returns>The counts.</returns>
    [HttpGet("Plays")]
    public ActionResult<object> Plays() => Ok(_plays.Apps());

    /// <summary>Starts counting again from nothing.</summary>
    /// <returns>Nothing.</returns>
    [HttpPost("Forget")]
    public ActionResult Forget()
    {
        _plays.Forget();
        return NoContent();
    }

    /// <summary>How the check is going, and the last one.</summary>
    /// <returns>The state.</returns>
    [HttpGet("Status")]
    public ActionResult<object> Status() => Ok(_tune.Status());

    /// <summary>Starts a check.</summary>
    /// <returns>Why it didn't start, or nothing.</returns>
    [HttpPost("Start")]
    public ActionResult<object> Start() => Ok(new { No = _tune.Start() });

    /// <summary>Stops it.</summary>
    /// <returns>Nothing.</returns>
    [HttpPost("Stop")]
    public ActionResult Stop()
    {
        _tune.Stop();
        return NoContent();
    }

    /// <summary>Changes the chosen settings.</summary>
    /// <param name="keys">Their names.</param>
    /// <returns>How many changed.</returns>
    [HttpPost("Apply")]
    public ActionResult<object> Apply([FromBody] string[] keys) => Ok(new { Changed = _tune.Apply(keys ?? Array.Empty<string>()) });

    /// <summary>Puts the settings back.</summary>
    /// <returns>How many went back.</returns>
    [HttpPost("Undo")]
    public ActionResult<object> Undo() => Ok(new { Changed = _tune.Undo() });
}
