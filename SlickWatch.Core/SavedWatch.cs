using System.Globalization;
using System.Net;
using System.Net.Mail;
using System.Text.RegularExpressions;

namespace SlickWatch.Core;

public sealed class SavedWatch
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public string Keywords { get; set; } = "";
    public string Exclusions { get; set; } = "";
    public decimal? MaximumPrice { get; set; }
    public int? MinimumScore { get; set; }
    public int? MinimumComments { get; set; }
    public bool MatchAny { get; set; }
    public static string[] Terms(string value) => value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Id) || string.IsNullOrWhiteSpace(Name) || Name.Length > 120)
            throw new ArgumentException("Give each watch a name (up to 120 characters).");
        if (Terms(Keywords).Length == 0) throw new ArgumentException("Enter at least one required keyword or phrase.");
        if (MaximumPrice <= 0 || MinimumScore < 0 || MinimumComments < 0)
            throw new ArgumentException("Price must be positive; score and comments must be zero or greater.");
    }
    public string Summary => $"{Name}: include {Keywords}" + (string.IsNullOrWhiteSpace(Exclusions) ? "" : $"; exclude {Exclusions}") +
        "; " + string.Join(MatchAny ? " OR " : " AND ", Conditions());
    private IEnumerable<string> Conditions()
    {
        if (MaximumPrice.HasValue) yield return $"USD price ≤ {MaximumPrice.Value.ToString("0.00", CultureInfo.InvariantCulture)}";
        if (MinimumScore.HasValue) yield return $"net thumbs ≥ {MinimumScore}";
        if (MinimumComments.HasValue) yield return $"comments ≥ {MinimumComments}";
        if (!MaximumPrice.HasValue && !MinimumScore.HasValue && !MinimumComments.HasValue) yield return "any matching active deal";
    }
    public bool Matches(Deal deal)
    {
        if (!Enabled || deal.Expired) return false;
        var text = deal.Title + " " + deal.Description;
        if (!Terms(Keywords).All(t => text.Contains(t, StringComparison.OrdinalIgnoreCase)) ||
            Terms(Exclusions).Any(t => text.Contains(t, StringComparison.OrdinalIgnoreCase))) return false;
        var checks = new List<bool>();
        if (MaximumPrice.HasValue) checks.Add(TitlePrice(deal.Title) is { } price && price <= MaximumPrice);
        if (MinimumScore.HasValue) checks.Add(deal.Score.HasValue && deal.Score >= MinimumScore);
        if (MinimumComments.HasValue) checks.Add(deal.Comments.HasValue && deal.Comments >= MinimumComments);
        return checks.Count == 0 || (MatchAny ? checks.Any(x => x) : checks.All(x => x));
    }
    public static decimal? TitlePrice(string title)
    {
        // Reject alternate prices, currencies, ranges and installment/rebate arithmetic.
        if (Regex.IsMatch(title, @"\b(CAD|AUD|NZD|HKD|rebate|monthly|month|payments|installment|was|from|save|savings|coupon|credit|gift|shipping|off)\b|[€£¥]|\$\s*\d[\d,.]*\s*[-–/]", RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1))) return null;
        var matches = Regex.Matches(title, @"(?<![\w$])\$(?<price>(?:\d{1,3}(?:,\d{3})+|\d+)(?:\.\d{2})?)(?![\d.,])", RegexOptions.None, TimeSpan.FromSeconds(1));
        if (matches.Count != 1 || title.Count(c => c == '$') != 1) return null;
        return decimal.TryParse(matches[0].Groups["price"].Value, NumberStyles.Number, CultureInfo.InvariantCulture, out var price) && price > 0 ? price : null;
    }
}

public sealed class EmailSettings
{
    public bool Enabled { get; set; }
    public string Host { get; set; } = "";
    public int Port { get; set; } = 587;
    public string Username { get; set; } = "";
    public string From { get; set; } = "";
    public string Recipient { get; set; } = "";
    public void Validate()
    {
        if (!Enabled) return;
        if (string.IsNullOrWhiteSpace(Host) || Port is < 1 or > 65535) throw new ArgumentException("Enter a mail server and valid port.");
        if (!MailAddress.TryCreate(From, out _) || !MailAddress.TryCreate(Recipient, out _)) throw new ArgumentException("Enter valid sender and recipient email addresses.");
    }
}

public interface IWatchEmailSender
{
    Task SendAsync(EmailSettings settings, string subject, string body, CancellationToken token);
}

public sealed class SmtpWatchEmailSender(string? passwordOverride = null) : IWatchEmailSender
{
    // Session-only; never serialized into state or exports.
    public static string SessionPassword { get; set; } = "";
    public async Task SendAsync(EmailSettings settings, string subject, string body, CancellationToken token)
    {
        settings.Validate();
        using var client = new SmtpClient(settings.Host, settings.Port) { EnableSsl = true, UseDefaultCredentials = false };
        if (!string.IsNullOrWhiteSpace(settings.Username))
        {
            var password = passwordOverride ?? SessionPassword;
            if (string.IsNullOrEmpty(password)) password = Environment.GetEnvironmentVariable("SLICKWATCH_SMTP_PASSWORD");
            if (string.IsNullOrEmpty(password)) throw new InvalidOperationException("Enter your email password again in Preferences after restarting the app.");
            client.Credentials = new NetworkCredential(settings.Username, password);
        }
        using var message = new MailMessage(settings.From, settings.Recipient) { Subject = subject.Replace('\r', ' ').Replace('\n', ' '), Body = body };
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        await client.SendMailAsync(message, timeout.Token);
    }
}

public static class WatchEmailDelivery
{
    public static async Task DeliverAsync(WatchState state, StateStore store, IWatchEmailSender sender, CancellationToken token)
    {
        if (!state.Email.Enabled) return;
        foreach (var watch in state.Watches.Where(w => w.Enabled).ToArray())
        foreach (var deal in state.Deals.Where(d => ((state.Settings.Frontpage && d.Sources.Contains("Frontpage")) || (state.Settings.Popular && d.Sources.Contains("Popular"))) && (d.PostedAt ?? d.FirstSeenAt) > DateTimeOffset.UtcNow.AddDays(-3)).ToArray())
        {
            token.ThrowIfCancellationRequested();
            var key = watch.Id + ":" + deal.Id;
            if (state.EmailedWatchDeals.Contains(key) || !watch.Matches(deal)) continue;
            await sender.SendAsync(state.Email, "SlickWatch: " + watch.Name,
                $"{deal.Title}\n{deal.Url}\n\n{watch.Summary}\nNet thumb score: {deal.Score?.ToString() ?? "unknown"}\nComments: {deal.Comments?.ToString() ?? "unknown"}", token);
            state.EmailedWatchDeals.Add(key);
            // Save each accepted message before attempting another one.
            await store.SaveAsync(state, CancellationToken.None);
        }
    }
}
