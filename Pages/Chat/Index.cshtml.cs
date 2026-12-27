using System;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;
using ProjectManagement.Configuration;
using ProjectManagement.Services.Chat;

namespace ProjectManagement.Pages.Chat;

/// <summary>
/// Full-page chat ("Messages"): every conversation, message search, and a large conversation
/// view. All data comes from /api/chat through the chat scripts (wwwroot/js/chat/); this page only renders the shell.
/// </summary>
[Authorize]
public sealed class IndexModel : PageModel
{
    private readonly IOptionsMonitor<ChatOptions> _options;
    private readonly ChatAccess _access;

    public IndexModel(IOptionsMonitor<ChatOptions> options, ChatAccess access)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _access = access ?? throw new ArgumentNullException(nameof(access));
    }

    /// <summary>
    /// False for an account nobody can write to (a test or service account): the layout leaves
    /// the chat scripts out for it, so the page says so instead of staying empty.
    /// </summary>
    public bool Available { get; private set; }

    /// <summary>Conversation to open, from ?with= (a user id).</summary>
    [BindProperty(SupportsGet = true, Name = "with")]
    public string? With { get; set; }

    /// <summary>Message to open the conversation at, from ?at= (a search hit).</summary>
    [BindProperty(SupportsGet = true, Name = "at")]
    public long? At { get; set; }

    /// <summary>"files" opens My files (the files you sent) instead of a conversation.</summary>
    [BindProperty(SupportsGet = true, Name = "view")]
    public string? View { get; set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        if (!_options.CurrentValue.Enabled)
        {
            return NotFound();
        }

        if (With is { Length: > 450 })
        {
            With = null;
        }

        if (At is <= 0)
        {
            At = null;
        }

        Available = await _access.ShowsChatAsync(User.FindFirstValue(ClaimTypes.NameIdentifier), cancellationToken);
        return Page();
    }
}
