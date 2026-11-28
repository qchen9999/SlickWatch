using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using SlickWatch.Core;

namespace SlickWatch.App;

// Linked into Android so both apps edit exactly the same rule format.
public sealed class WatchesEditor : StackPanel
{
    private readonly List<Func<SavedWatch>> readers = [];
    private readonly StackPanel rows = new() { Spacing = 12 };
    private readonly CheckBox emailEnabled;
    private readonly TextBox host, port, username, password, from, recipient;
    public WatchesEditor(WatchState state)
    {
        Spacing = 8;
        Children.Add(Label("Saved item watches", 22));
        Children.Add(Label("Required and excluded phrases are separated by commas. Every required phrase must appear in the title or description. Exclusions always apply. Blank numeric fields impose no limit."));
        Children.Add(Label("Prices use a single clear US-dollar amount in the title. Missing, multiple, or ambiguous prices cannot pass a price rule. Net thumbs are the feed's net score, not the number of positive voters."));
        Children.Add(rows);
        foreach (var watch in state.Watches) AddWatch(watch);
        var add = new Button { Content = "Add item watch" }; Children.Add(add);
        add.Click += (_, _) => AddWatch(new SavedWatch());
        Children.Add(Label("Email notifications", 22));
        emailEnabled = new CheckBox { Content = "Email me about saved-watch matches", IsChecked = state.Email.Enabled }; Children.Add(emailEnabled);
        host = Field(this, "Mail server (STARTTLS)", state.Email.Host);
        port = Field(this, "Mail server port (usually 587; implicit TLS / 465 is unsupported)", state.Email.Port.ToString());
        username = Field(this, "Mail username (blank for an unauthenticated relay)", state.Email.Username);
        password = Field(this, "Mail password / app password (kept until the app exits)", SmtpWatchEmailSender.SessionPassword); password.PasswordChar = '●';
        from = Field(this, "Sender email", state.Email.From);
        recipient = Field(this, "Send notifications to", state.Email.Recipient);
        Children.Add(Label("Save preferences to apply changes. Email checks are independent of popup notifications. Active watches check recent collected deals, including existing matches on the next successful check. Each watch emails once per deal. Failed sends retry on the next check. After restarting, enter the password again; Android can restart the app process in the background."));
        var test = new Button { Content = "Send test email" }; Children.Add(test);
        var status = Label(""); Children.Add(status);
        test.Click += async (_, _) =>
        {
            test.IsEnabled = false;
            try
            {
                var settings = ReadEmail(); settings.Enabled = true; settings.Validate();
                await new SmtpWatchEmailSender(password.Text ?? "").SendAsync(settings, "SlickWatch test", "Your SlickWatch email settings work.", CancellationToken.None);
                status.Text = "Test email accepted by your mail server.";
            }
            catch (Exception ex) { status.Text = "Test email failed: " + ex.Message; }
            finally { test.IsEnabled = true; }
        };
    }
    public List<SavedWatch> ReadWatches() => readers.Select(read => read()).ToList();
    public EmailSettings ReadEmail()
    {
        var value = new EmailSettings { Enabled = emailEnabled.IsChecked == true, Host = host.Text?.Trim() ?? "", Port = int.TryParse(port.Text, out var n) ? n : 0,
            Username = username.Text?.Trim() ?? "", From = from.Text?.Trim() ?? "", Recipient = recipient.Text?.Trim() ?? "" };
        value.Validate(); return value;
    }
    public void ApplyPassword() => SmtpWatchEmailSender.SessionPassword = password.Text ?? "";
    private void AddWatch(SavedWatch watch)
    {
        var panel = new StackPanel { Spacing = 6, Margin = new Thickness(12) };
        var border = new Border { BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1), Child = panel }; rows.Children.Add(border);
        var enabled = new CheckBox { Content = "Watch enabled", IsChecked = watch.Enabled }; panel.Children.Add(enabled);
        var name = Field(panel, "Item / watch name", watch.Name);
        var keywords = Field(panel, "Required keywords or phrases (comma separated)", watch.Keywords);
        var exclusions = Field(panel, "Excluded keywords or phrases (comma separated)", watch.Exclusions);
        var price = Field(panel, "Maximum USD price (inclusive)", watch.MaximumPrice?.ToString(CultureInfo.InvariantCulture) ?? "");
        var score = Field(panel, "Minimum net thumb score (inclusive)", watch.MinimumScore?.ToString() ?? "");
        var comments = Field(panel, "Minimum comments (inclusive)", watch.MinimumComments?.ToString() ?? "");
        var any = new CheckBox { Content = "Match ANY numeric condition (otherwise require ALL)", IsChecked = watch.MatchAny }; panel.Children.Add(any);
        SavedWatch Read()
        {
            var value = new SavedWatch { Id = watch.Id, Name = name.Text?.Trim() ?? "", Enabled = enabled.IsChecked == true,
                Keywords = keywords.Text ?? "", Exclusions = exclusions.Text ?? "", MaximumPrice = Decimal(price), MinimumScore = Integer(score), MinimumComments = Integer(comments), MatchAny = any.IsChecked == true };
            value.Validate(); return value;
        }
        Func<SavedWatch> read = Read; readers.Add(read);
        var preview = Label(""); panel.Children.Add(preview);
        void Preview()
        {
            try { preview.Text = Read().Summary; }
            catch (ArgumentException ex) { preview.Text = ex.Message; }
        }
        foreach (var input in new[] { name, keywords, exclusions, price, score, comments }) input.TextChanged += (_, _) => Preview();
        any.IsCheckedChanged += (_, _) => Preview(); Preview();
        var remove = new Button { Content = "Remove watch" }; panel.Children.Add(remove);
        remove.Click += (_, _) => { readers.Remove(read); rows.Children.Remove(border); };
    }
    private static decimal? Decimal(TextBox box) => string.IsNullOrWhiteSpace(box.Text) ? null : decimal.TryParse(box.Text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var n) ? n : throw new ArgumentException("Enter a valid price using a decimal point, without a currency symbol.");
    private static int? Integer(TextBox box) => string.IsNullOrWhiteSpace(box.Text) ? null : int.TryParse(box.Text, out var n) ? n : throw new ArgumentException("Enter a whole number for score or comments.");
    private static TextBlock Label(string text, int size = 12) => new() { Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap };
    private static TextBox Field(StackPanel panel, string label, string value)
    {
        panel.Children.Add(Label(label)); var box = new TextBox { Text = value }; panel.Children.Add(box); return box;
    }
}
