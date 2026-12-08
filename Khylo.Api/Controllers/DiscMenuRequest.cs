using System.ComponentModel.DataAnnotations;

namespace Khylo.Api.Controllers;

/// <summary>What someone did in a disc's own menu.</summary>
public class DiscMenuRequest
{
    /// <summary>Gets or sets the state that came with the menu being shown.</summary>
    [Required]
    [StringLength(400)]
    public string State { get; set; } = string.Empty;

    /// <summary>Gets or sets the page of buttons being shown, from 0.</summary>
    public int Page { get; set; }

    /// <summary>Gets or sets the button pressed, from 1.</summary>
    public int Button { get; set; }
}
