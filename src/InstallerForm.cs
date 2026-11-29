using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;

namespace OptionsPatch;

internal sealed class InstallerForm : Form
{
    private const string BlogUrl = "https://blog.yuki.sh";
    private const string RepositoryUrl = "https://github.com/xueelf/BlackSoulsQoLPatch";

    private readonly string gameDir = AppContext.BaseDirectory;
    private readonly string archivePath;
    private readonly string backupPath;
    private readonly Label gameValueLabel;
    private readonly Label platformValueLabel;
    private readonly Label languageValueLabel;
    private readonly Label statusValueLabel;
    private readonly Button installButton;
    private readonly Button uninstallButton;
    private readonly Label messageLabel;
    private readonly ProgressBar progressBar;
    private readonly Font footerFont;
    private readonly Image coverImage;
    private readonly bool detected;
    private bool busy;

    public InstallerForm()
    {
        archivePath = Path.Combine(gameDir, "Game.rgss3a");
        backupPath = archivePath + Program.BackupSuffix;

        Text = Program.ProductName;
        Icon = System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowIcon = true;
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(420, 626);
        Font = SystemFonts.MessageBoxFont;

        coverImage = LoadCover();
        var coverBox = new PictureBox
        {
            Location = new Point(16, 12),
            Size = new Size(388, 291),
            SizeMode = PictureBoxSizeMode.Zoom,
            BorderStyle = BorderStyle.FixedSingle,
            Image = coverImage,
        };
        Controls.Add(coverBox);

        var infoTable = new TableLayoutPanel
        {
            Location = new Point(16, 316),
            Size = new Size(388, 88),
            ColumnCount = 2,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
        };
        string gameCaption = Program.T("installer.gui.game");
        string platformCaption = Program.T("installer.gui.platform");
        string languageCaption = Program.T("installer.gui.language");
        string statusCaption = Program.T("installer.gui.status");
        string[] captions = { gameCaption, platformCaption, languageCaption, statusCaption };
        int captionWidth = captions.Max(caption => TextRenderer.MeasureText(caption, Font).Width) + 4;
        infoTable.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, captionWidth));
        infoTable.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));

        gameValueLabel = AddInfoRow(infoTable, gameCaption);
        platformValueLabel = AddInfoRow(infoTable, platformCaption);
        languageValueLabel = AddInfoRow(infoTable, languageCaption);
        statusValueLabel = AddInfoRow(infoTable, statusCaption);
        Controls.Add(infoTable);

        installButton = new Button
        {
            Location = new Point(16, 416),
            Size = new Size(388, 34),
            TextAlign = ContentAlignment.MiddleCenter,
            UseVisualStyleBackColor = true,
        };
        installButton.Click += async (_, _) => await RunOperationAsync(true);
        Controls.Add(installButton);

        uninstallButton = new Button
        {
            Location = new Point(16, 458),
            Size = new Size(388, 34),
            TextAlign = ContentAlignment.MiddleCenter,
            UseVisualStyleBackColor = true,
        };
        uninstallButton.Click += async (_, _) => await RunOperationAsync(false);
        Controls.Add(uninstallButton);

        messageLabel = new Label
        {
            Location = new Point(16, 502),
            Size = new Size(388, 66),
            AutoSize = false,
            TextAlign = ContentAlignment.TopLeft,
            UseMnemonic = false,
        };
        Controls.Add(messageLabel);

        progressBar = new ProgressBar
        {
            Location = new Point(16, 572),
            Size = new Size(388, 14),
            Style = ProgressBarStyle.Marquee,
            MarqueeAnimationSpeed = 30,
            Visible = false,
        };
        Controls.Add(progressBar);

        footerFont = new Font(Font.FontFamily, 7.5F);
        var authorLink = new LinkLabel
        {
            Text = "Copyright © 2026 Yuki",
            AutoSize = true,
            Font = footerFont,
            LinkBehavior = LinkBehavior.AlwaysUnderline,
            Location = new Point(16, 594),
        };
        int authorStart = authorLink.Text.IndexOf("Yuki", StringComparison.Ordinal);
        authorLink.LinkArea = new LinkArea(authorStart, "Yuki".Length);
        authorLink.LinkClicked += (_, _) => OpenUrl(BlogUrl);
        Controls.Add(authorLink);

        string versionText = "v" + Program.Version;
        var versionLink = new LinkLabel
        {
            Text = versionText,
            AutoSize = true,
            Font = footerFont,
            LinkBehavior = LinkBehavior.AlwaysUnderline,
        };
        versionLink.Location = new Point(
            16 + 388 - TextRenderer.MeasureText(versionText, footerFont).Width,
            594);
        versionLink.LinkClicked += (_, _) => OpenUrl(RepositoryUrl);
        Controls.Add(versionLink);

        var inspection = Program.InspectGame(gameDir, archivePath);
        detected = inspection.Detected;
        if (detected)
        {
            gameValueLabel.Text = inspection.Name;
            platformValueLabel.Text = inspection.Platform;
            languageValueLabel.Text = inspection.Language;
            UpdateState();
            messageLabel.Text = Program.T("installer.gui.ready");
        }
        else
        {
            gameValueLabel.Text = Program.T("installer.gui.not_detected");
            platformValueLabel.Text = "—";
            languageValueLabel.Text = "—";
            statusValueLabel.Text = "—";
            installButton.Text = Program.T("installer.gui.action.install");
            uninstallButton.Text = Program.T("installer.gui.action.uninstall");
            installButton.Enabled = false;
            uninstallButton.Enabled = false;
            messageLabel.ForeColor = Color.Firebrick;
            messageLabel.Text = inspection.Error!;
        }

        FormClosing += OnFormClosing;
    }

    private static Label AddInfoRow(TableLayoutPanel table, string caption)
    {
        int row = table.RowStyles.Count;
        table.RowCount = row + 1;
        table.RowStyles.Add(new RowStyle(SizeType.Absolute, 22F));

        var captionLabel = new Label
        {
            Text = caption,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
            Margin = Padding.Empty,
            AutoSize = false,
        };
        var valueLabel = new Label
        {
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
            Margin = Padding.Empty,
            AutoSize = false,
        };
        table.Controls.Add(captionLabel, 0, row);
        table.Controls.Add(valueLabel, 1, row);
        return valueLabel;
    }

    private static Image LoadCover()
    {
        using Stream stream = Program.OpenResource("Cover.png");
        using var image = Image.FromStream(stream);
        return new Bitmap(image);
    }

    private void UpdateState()
    {
        bool installed = File.Exists(backupPath);
        statusValueLabel.Text = Program.T(installed
            ? "installer.gui.status.installed"
            : "installer.gui.status.uninstalled");
        installButton.Text = Program.T(installed
            ? "installer.gui.action.reinstall"
            : "installer.gui.action.install");
        uninstallButton.Text = Program.T("installer.gui.action.uninstall");
        installButton.Enabled = detected;
        uninstallButton.Enabled = detected && installed;
    }

    private async Task RunOperationAsync(bool install)
    {
        if (busy || !detected)
        {
            return;
        }

        if (Program.IsGameRunning(gameDir))
        {
            ShowError(Program.T("installer.check.running"));
            return;
        }

        busy = true;
        installButton.Enabled = false;
        uninstallButton.Enabled = false;
        if (install)
        {
            installButton.Text = Program.T("installer.gui.installing");
        }
        else
        {
            uninstallButton.Text = Program.T("installer.gui.uninstalling");
        }

        messageLabel.ForeColor = SystemColors.ControlText;
        messageLabel.Text = Program.T(install
            ? "installer.gui.installing"
            : "installer.gui.uninstalling") + Environment.NewLine + Program.T("installer.gui.please_wait");
        progressBar.Visible = true;
        UseWaitCursor = true;

        string? error;
        try
        {
            error = await Task.Run(() => install
                ? Program.Install(archivePath, backupPath, ReportProgress)
                : Program.Uninstall(archivePath, backupPath));
        }
        catch (Exception ex)
        {
            error = Program.TF("installer.gui.error", ex.Message);
        }

        busy = false;
        UseWaitCursor = false;
        progressBar.Visible = false;
        UpdateState();

        if (error == null)
        {
            messageLabel.ForeColor = SystemColors.ControlText;
            messageLabel.Text = Program.T(install
                ? "installer.install.done"
                : "installer.uninstall.done");
        }
        else
        {
            ShowError(error);
        }
    }

    private void ReportProgress(string message)
    {
        RunOnUi(() =>
        {
            if (!busy)
            {
                return;
            }

            messageLabel.ForeColor = SystemColors.ControlText;
            messageLabel.Text = message + Environment.NewLine + Program.T("installer.gui.please_wait");
        });
    }

    private void ShowError(string message)
    {
        messageLabel.ForeColor = Color.Firebrick;
        messageLabel.Text = message;
        MessageBox.Show(message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
    }

    private void RunOnUi(Action action)
    {
        if (IsDisposed)
        {
            return;
        }

        if (InvokeRequired)
        {
            BeginInvoke(action);
        }
        else
        {
            action();
        }
    }

    private void OnFormClosing(object? sender, FormClosingEventArgs e)
    {
        if (!busy)
        {
            return;
        }

        e.Cancel = true;
        MessageBox.Show(
            Program.T("installer.gui.busy"),
            Text,
            MessageBoxButtons.OK,
            MessageBoxIcon.Information);
    }

    private static void OpenUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, Program.ProductName, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            coverImage.Dispose();
            footerFont.Dispose();
        }

        base.Dispose(disposing);
    }
}
