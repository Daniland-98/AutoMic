using System;
using System.Drawing;
using System.Windows.Forms;

namespace AutoMic
{
    internal sealed class HotkeyDialog : Form
    {
        private static readonly KeysConverter KeyNames = new KeysConverter();
        private readonly ShortcutCaptureBox input;
        private readonly Button confirm = new Button { AutoSize = true, Enabled = false };
        private readonly Label error = new Label { Dock = DockStyle.Fill, AutoEllipsis = true };
        private Keys shortcut;

        internal HotkeyDialog(string language, Keys current, Func<Keys, LocalText> save)
        {
            Text = Texts.EditMuteShortcut.In(language);
            Font = SystemFonts.MessageBoxFont;
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            ShowInTaskbar = false;
            MaximizeBox = false;
            MinimizeBox = false;
            AutoScaleMode = AutoScaleMode.Font;
            ClientSize = new Size(450, 195);

            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(14), ColumnCount = 1, RowCount = 5 };
            foreach (int height in new[] { 22, 32, 42, 34, 32 })
                layout.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
            layout.Controls.Add(new Label { Text = Texts.ShortcutKey.In(language), AutoSize = true, Anchor = AnchorStyles.Left }, 0, 0);
            input = new ShortcutCaptureBox(CaptureShortcut)
            {
                AccessibleName = Texts.ShortcutKey.In(language),
                Dock = DockStyle.Fill,
                Text = Display(current)
            };
            layout.Controls.Add(input, 0, 1);
            layout.Controls.Add(new Label { Text = Texts.ShortcutCaptureHint.In(language), Dock = DockStyle.Fill }, 0, 2);
            layout.Controls.Add(error, 0, 3);
            confirm.Text = Texts.ShortcutConfirm.In(language);
            var cancel = new Button { AutoSize = true, Text = Texts.Cancel.In(language), DialogResult = DialogResult.Cancel };
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, FlowDirection = FlowDirection.RightToLeft, WrapContents = false };
            cancel.TabIndex = 1;
            buttons.Controls.AddRange(new Control[] { cancel, confirm });
            layout.Controls.Add(buttons, 0, 4);
            Controls.Add(layout);
            AcceptButton = confirm;
            CancelButton = cancel;
            ActiveControl = input;
            confirm.Click += (sender, args) =>
            {
                LocalText failure = save(shortcut);
                if (failure == null) DialogResult = DialogResult.OK;
                else
                {
                    error.Text = failure.In(language);
                    input.Select();
                }
            };
        }

        internal void CaptureRegisteredShortcut(Keys value)
        {
            if (input.Focused) CaptureShortcut(value);
        }

        private void CaptureShortcut(Keys value)
        {
            shortcut = value;
            input.Text = Display(value);
            error.Text = string.Empty;
            confirm.Enabled = true;
            confirm.Select();
        }

        internal static string Display(Keys shortcut)
        {
            return KeyNames.ConvertToInvariantString(shortcut);
        }

        private sealed class ShortcutCaptureBox : TextBox
        {
            private readonly Action<Keys> capture;
            private Keys pendingShortcut;

            internal ShortcutCaptureBox(Action<Keys> capture)
            {
                this.capture = capture;
                ReadOnly = true;
                ShortcutsEnabled = false;
            }

            protected override bool ProcessCmdKey(ref Message message, Keys keyData)
            {
                Keys key = keyData & Keys.KeyCode;
                switch (key)
                {
                    case Keys.None:
                    case Keys.ControlKey:
                    case Keys.LControlKey:
                    case Keys.RControlKey:
                    case Keys.ShiftKey:
                    case Keys.LShiftKey:
                    case Keys.RShiftKey:
                    case Keys.Menu:
                    case Keys.LMenu:
                    case Keys.RMenu:
                    case Keys.LWin:
                    case Keys.RWin:
                    case Keys.ProcessKey:
                    case Keys.Packet:
                        break;
                    default:
                        if (key != (pendingShortcut & Keys.KeyCode)) pendingShortcut = keyData;
                        break;
                }
                return true;
            }

            protected override void OnKeyUp(KeyEventArgs args)
            {
                if (pendingShortcut != Keys.None && args.KeyCode == (pendingShortcut & Keys.KeyCode))
                {
                    // Finish on release so a held Enter cannot also confirm the assignment.
                    Keys value = pendingShortcut;
                    pendingShortcut = Keys.None;
                    args.Handled = true;
                    capture(value);
                }
                base.OnKeyUp(args);
            }

            protected override void OnLostFocus(EventArgs args)
            {
                pendingShortcut = Keys.None;
                base.OnLostFocus(args);
            }
        }
    }
}
