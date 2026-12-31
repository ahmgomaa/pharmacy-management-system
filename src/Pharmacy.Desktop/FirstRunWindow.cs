using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Pharmacy.Desktop.Core.Data;
using Pharmacy.Desktop.Core.Localization;

namespace Pharmacy.Desktop;

/// <summary>
/// The first thing a pharmacy sees of the portable program: what it is doing while it prepares the database, and
/// the one question it has to ask - the administrator's password. It follows the program's language switch, and
/// every step it reaches is printed as it happens rather than leaving a blank window for two minutes.
/// </summary>
public sealed class FirstRunWindow : Window
{
    private readonly EmbeddedEngine _engine;
    private readonly Loc _loc;
    private readonly TextBlock _status;
    private readonly TextBlock _detail;
    private readonly PasswordBox _password;
    private readonly PasswordBox _confirm;
    private readonly TextBlock _error;
    private readonly StackPanel _passwordPanel;
    private TaskCompletionSource<string?>? _passwordAnswer;

    public FirstRunWindow(EmbeddedEngine engine, Loc loc)
    {
        _engine = engine;
        _loc = loc;

        Title = loc.IsArabic ? "إعداد برنامج الصيدلية" : "Setting up the pharmacy program";
        Width = 620;
        Height = 340;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ResizeMode = ResizeMode.NoResize;
        Background = Brushes.White;
        FlowDirection = loc.IsArabic ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

        var heading = new TextBlock
        {
            Text = loc.IsArabic
                ? "البرنامج بيجهّز قاعدة البيانات على الجهاز ده. أول مرة بس، وبتاخد دقيقة أو دقيقتين."
                : "The program is preparing the database on this machine. First time only, and it takes a minute or two.",
            FontSize = 15,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 14)
        };

        _status = new TextBlock { FontSize = 13, Margin = new Thickness(0, 0, 0, 4), TextWrapping = TextWrapping.Wrap };
        _detail = new TextBlock
        {
            FontSize = 11,
            Foreground = Brushes.DimGray,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 10)
        };

        _password = new PasswordBox { Margin = new Thickness(0, 4, 0, 4) };
        _confirm = new PasswordBox { Margin = new Thickness(0, 4, 0, 4) };
        _error = new TextBlock { Foreground = Brushes.Firebrick, FontSize = 11, TextWrapping = TextWrapping.Wrap };

        _passwordPanel = new StackPanel { Visibility = Visibility.Collapsed };
        _passwordPanel.Children.Add(new TextBlock
        {
            Text = loc.IsArabic
                ? "اختار كلمة سر الأدمن اللي هتدخل بيها. 8 حروف على الأقل، واكتبها في ورقة."
                : "Choose the administrator password you will sign in with. At least 8 characters, and write it down.",
            FontSize = 13,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 4)
        });
        _passwordPanel.Children.Add(new TextBlock { Text = loc.IsArabic ? "كلمة السر" : "Password", FontSize = 11 });
        _passwordPanel.Children.Add(_password);
        _passwordPanel.Children.Add(new TextBlock { Text = loc.IsArabic ? "كلمة السر تاني" : "The same password again", FontSize = 11 });
        _passwordPanel.Children.Add(_confirm);
        _passwordPanel.Children.Add(_error);

        var save = new Button
        {
            Content = loc.IsArabic ? "حفظ وبدء البرنامج" : "Save and start the program",
            Padding = new Thickness(14, 6, 14, 6),
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 8, 0, 0)
        };
        save.Click += (_, _) => AcceptPassword();
        _passwordPanel.Children.Add(save);

        Content = new StackPanel
        {
            Margin = new Thickness(26, 22, 26, 18),
            Children = { heading, _status, _detail, _passwordPanel }
        };
    }

    /// <summary>
    /// Prepares the engine, the schema and the first administrator, then returns the connection string the
    /// screens use. Safe to run again after a failure: every step asks the database what it already has.
    /// </summary>
    public async Task<string> PrepareAsync(string[] args)
    {
        var progress = new Progress<string>(Report);
        var connectionString = await _engine.StartAsync(progress, CancellationToken.None);

        await _engine.ProvisionAsync(progress, CancellationToken.None);

        if (!_engine.Settings.AdministratorCreated)
        {
            var password = Environment.GetEnvironmentVariable("PMS_ADMIN_PASSWORD");
            if (string.IsNullOrWhiteSpace(password))
            {
                // A capture with no password configured cannot stop and ask, so it says what it did not do
                // rather than pretending the account exists.
                if (args.Contains("--screenshots", StringComparer.OrdinalIgnoreCase))
                {
                    Report(_loc.IsArabic
                        ? "مفيش كلمة سر أدمن متحددة في هذا التشغيل، فالحساب مش هيتعمل."
                        : "No administrator password was configured for this run, so no account was made.");
                    return connectionString;
                }

                password = await AskPasswordAsync();
                if (password is null)
                {
                    throw new InvalidOperationException(_loc.IsArabic
                        ? "مفيش كلمة سر أدمن، فمش ممكن نكمل."
                        : "No administrator password was given, so the setup cannot finish.");
                }
            }

            Report(_loc.IsArabic ? "إنشاء حساب الأدمن" : "creating the administrator account");
            Environment.SetEnvironmentVariable("PMS_ADMIN_PASSWORD", password);

            // The seeder builds its own connection when nothing tells it otherwise, and its fallback is the
            // built-in default port. On a copy that carries its own engine the database is somewhere else, so
            // it is told, and the variable is put back afterwards so the next launch still finds the engine.
            var previousConnection = Environment.GetEnvironmentVariable("ConnectionStrings__Pms");
            Environment.SetEnvironmentVariable("ConnectionStrings__Pms", connectionString);

            // A staff password nobody set is made up by the seeder and printed once, and on a copy that makes its
            // own database the console it prints to is one nobody can read. Its lines are taken here instead and
            // the ones that carry a password are shown in this window and written into the setup log beside it:
            // without that, the pharmacist's and the cashier's accounts would have a password nobody knows.
            var seederSaid = new StringWriter();
            var console = Console.Out;
            int seeded;
            try
            {
                Console.SetOut(seederSaid);
                seeded = await Pharmacy.Seeding.Seeder.RunAsync(Array.Empty<string>());
            }
            finally
            {
                Console.SetOut(console);
                Environment.SetEnvironmentVariable("ConnectionStrings__Pms", previousConnection);
            }

            foreach (var line in seederSaid.ToString().Split('\n'))
            {
                if (line.Contains("generated password", StringComparison.Ordinal))
                {
                    Report(line.Trim());
                }
            }

            if (seeded != 0)
            {
                throw new InvalidOperationException(_loc.IsArabic
                    ? "تعذر إنشاء حساب الأدمن."
                    : "The administrator account could not be created.");
            }

            _engine.MarkAdministratorCreated();
        }

        Report(_loc.IsArabic ? "البرنامج جاهز" : "the program is ready");
        return connectionString;
    }

    private void Report(string message)
    {
        _detail.Text = _status.Text;
        _status.Text = message;

        // The window is the only thing a pharmacist sees during a first run, and a capture has nobody to read it:
        // every line it shows is also written down, so a setup that stops can say where it stopped.
        try
        {
            Directory.CreateDirectory(_engine.LogDir);
            File.AppendAllText(
                Path.Combine(_engine.LogDir, "setup.log"),
                $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {message}{Environment.NewLine}"); // clock: a line in the installer's own log, written on the machine that is installing
        }
        catch (IOException)
        {
            // The window still says it; the file is a convenience.
        }
    }

    private Task<string?> AskPasswordAsync()
    {
        _passwordPanel.Visibility = Visibility.Visible;
        _passwordAnswer = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        return _passwordAnswer.Task;
    }

    private void AcceptPassword()
    {
        if (_passwordAnswer is null)
        {
            return;
        }

        var first = _password.Password;
        var second = _confirm.Password;

        if (first.Length < 8)
        {
            _error.Text = _loc.IsArabic ? "كلمة السر أقصر من 8 حروف." : "The password is shorter than 8 characters.";
            return;
        }

        if (!string.Equals(first, second, StringComparison.Ordinal))
        {
            _error.Text = _loc.IsArabic ? "الكلمتين مش زي بعض." : "The two passwords do not match.";
            return;
        }

        _error.Text = string.Empty;
        _passwordPanel.Visibility = Visibility.Collapsed;
        _passwordAnswer.TrySetResult(first);
    }
}
