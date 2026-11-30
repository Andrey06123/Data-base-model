using System.Drawing;
using System.Windows.Forms;
using DataBaseModel.Schema;
using DataBaseModel.Util;

namespace DataBaseModel.Gui
{
    /// <summary>Small dialogs built in code (no designer files).</summary>
    internal static class Dialogs
    {
        /// <summary>
        /// Asks for the values of a new row. Returns the INSERT command, or null when cancelled.
        /// An empty field of a column with a default value is left out of the command.
        /// </summary>
        public static string AskInsert(IWin32Window owner, TableSchema schema)
        {
            using (Form form = NewDialog("Insert into " + schema.Name))
            {
                TableLayoutPanel grid = NewGrid(schema.ColumnCount);
                TextBox[] boxes = new TextBox[schema.ColumnCount];
                for (int i = 0; i < schema.ColumnCount; i++)
                {
                    Column c = schema[i];
                    string hint = c.TypeText + (c.HasDefault ? ", default " + c.Default.ToString() : ", required")
                        + (c.Type == DataType.Date ? " (dd.MM.yyyy)" : "");
                    grid.Controls.Add(new Label { Text = c.Name + ":", AutoSize = true, Anchor = AnchorStyles.Left }, 0, i);
                    boxes[i] = new TextBox { Width = 260, PlaceholderText = hint };
                    grid.Controls.Add(boxes[i], 1, i);
                }
                if (!Show(owner, form, grid)) return null;

                TextBuilder cols = new TextBuilder();
                TextBuilder vals = new TextBuilder();
                for (int i = 0; i < schema.ColumnCount; i++)
                {
                    string text = boxes[i].Text;
                    if (text.Length == 0 && schema[i].HasDefault) continue;
                    if (cols.Length > 0)
                    {
                        cols.Append(", ");
                        vals.Append(", ");
                    }
                    cols.Append(schema[i].Name);
                    vals.Append(ToLiteral(text, schema[i].Type));
                }
                if (cols.Length == 0) return "INSERT INTO " + schema.Name + " VALUES " + DefaultsOnly(schema);
                return "INSERT INTO " + schema.Name + "(" + cols + ") VALUES (" + vals + ")";
            }
        }

        /// <summary>Asks for an index name and column. Returns the CREATE INDEX command or null.</summary>
        public static string AskCreateIndex(IWin32Window owner, TableSchema schema)
        {
            using (Form form = NewDialog("Create index on " + schema.Name))
            {
                TableLayoutPanel grid = NewGrid(2);
                TextBox name = new TextBox { Width = 220, Text = schema.Name + "_" + schema[0].Name };
                ComboBox column = new ComboBox { Width = 220, DropDownStyle = ComboBoxStyle.DropDownList };
                for (int i = 0; i < schema.ColumnCount; i++) column.Items.Add(schema[i].Name);
                column.SelectedIndex = 0;
                column.SelectedIndexChanged += (s, e) => name.Text = schema.Name + "_" + column.SelectedItem;
                grid.Controls.Add(new Label { Text = "Index name:", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 0);
                grid.Controls.Add(name, 1, 0);
                grid.Controls.Add(new Label { Text = "Column:", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 1);
                grid.Controls.Add(column, 1, 1);
                if (!Show(owner, form, grid)) return null;
                return "CREATE INDEX " + name.Text + " ON " + schema.Name + " (" + column.SelectedItem + ")";
            }
        }

        /// <summary>Asks for one line of text; returns null when cancelled.</summary>
        public static string AskText(IWin32Window owner, string title, string label, string initial)
        {
            using (Form form = NewDialog(title))
            {
                TableLayoutPanel grid = NewGrid(1);
                TextBox box = new TextBox { Width = 320, Text = initial };
                grid.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left }, 0, 0);
                grid.Controls.Add(box, 1, 0);
                return Show(owner, form, grid) ? box.Text : null;
            }
        }

        /// <summary>Shows a long text (e.g. the CHECK report).</summary>
        public static void ShowText(IWin32Window owner, string title, string text)
        {
            using (Form form = NewDialog(title))
            {
                form.FormBorderStyle = FormBorderStyle.Sizable;
                form.ClientSize = new Size(640, 360);
                TextBox box = new TextBox
                {
                    Multiline = true,
                    ReadOnly = true,
                    ScrollBars = ScrollBars.Both,
                    WordWrap = false,
                    Dock = DockStyle.Fill,
                    Font = new Font(FontFamily.GenericMonospace, 9f),
                    Text = WithWindowsNewLines(text),
                };
                form.Controls.Add(box);
                form.ShowDialog(owner);
            }
        }

        public static string WithWindowsNewLines(string text)
        {
            TextBuilder sb = new TextBuilder();
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] == '\n' && (i == 0 || text[i - 1] != '\r')) sb.Append('\r');
                sb.Append(text[i]);
            }
            return sb.ToString();
        }

        /// <summary>Writes a value typed by the user as a literal of the command language.</summary>
        public static string ToLiteral(string text, DataType type)
        {
            if (type == DataType.Int && Text.TryParseLong(Text.Strip(text), out long n)) return Text.FromLong(n);
            TextBuilder sb = new TextBuilder();
            sb.Append('\'');
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] == '\'') sb.Append('\'');
                sb.Append(text[i]);
            }
            return sb.Append('\'').ToString();
        }

        private static string DefaultsOnly(TableSchema schema)
        {
            TextBuilder sb = new TextBuilder();
            sb.Append('(');
            for (int i = 0; i < schema.ColumnCount; i++)
            {
                if (i > 0) sb.Append(", ");
                sb.Append(schema[i].Default.ToLiteral());
            }
            return sb.Append(')').ToString();
        }

        private static Form NewDialog(string title) => new Form
        {
            Text = title,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterParent,
            MinimizeBox = false,
            MaximizeBox = false,
            ShowInTaskbar = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(10),
        };

        private static TableLayoutPanel NewGrid(int rows) => new TableLayoutPanel
        {
            ColumnCount = 2,
            RowCount = rows,
            AutoSize = true,
            Dock = DockStyle.Top,
        };

        private static bool Show(IWin32Window owner, Form form, Control content)
        {
            FlowLayoutPanel buttons = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.RightToLeft,
                Dock = DockStyle.Bottom,
                AutoSize = true,
                Padding = new Padding(0, 8, 0, 0),
            };
            Button ok = new Button { Text = "OK", DialogResult = DialogResult.OK };
            Button cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel };
            buttons.Controls.Add(cancel);
            buttons.Controls.Add(ok);
            form.AcceptButton = ok;
            form.CancelButton = cancel;
            TableLayoutPanel outer = new TableLayoutPanel { ColumnCount = 1, RowCount = 2, AutoSize = true, Dock = DockStyle.Fill };
            outer.Controls.Add(content, 0, 0);
            outer.Controls.Add(buttons, 0, 1);
            form.Controls.Add(outer);
            return form.ShowDialog(owner) == DialogResult.OK;
        }
    }
}
