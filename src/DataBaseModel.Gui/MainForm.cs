using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using DataBaseModel.Schema;
using DataBaseModel.Sql;
using DataBaseModel.Storage;
using DataBaseModel.Util;
using T = DataBaseModel.Util.Text;

namespace DataBaseModel.Gui
{
    /// <summary>
    /// Main window: object browser (tables and their indexes) on the left; table statistics,
    /// a paged grid of rows and a query editor on the right. Every operation goes through
    /// the <see cref="Database"/> API.
    /// </summary>
    internal sealed class MainForm : Form
    {
        private const int PageSize = 200;

        private readonly TreeView _tree = new TreeView { Dock = DockStyle.Fill, HideSelection = false };
        private readonly ListView _info = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, GridLines = true };
        private readonly DataGridView _grid = new DataGridView
        {
            Dock = DockStyle.Fill,
            ReadOnly = true,
            AllowUserToAddRows = false,
            AllowUserToDeleteRows = false,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.DisplayedCells,
            RowHeadersVisible = false,
        };
        private readonly TextBox _query = new TextBox
        {
            Dock = DockStyle.Fill,
            Multiline = true,
            ScrollBars = ScrollBars.Vertical,
            AcceptsReturn = true,
            Font = new Font(FontFamily.GenericMonospace, 10f),
        };
        private readonly TextBox _output = new TextBox
        {
            Dock = DockStyle.Fill,
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Vertical,
            Font = new Font(FontFamily.GenericMonospace, 9f),
        };
        private readonly Label _pageLabel = new Label { AutoSize = true, Padding = new Padding(0, 6, 0, 0) };
        private readonly Button _prev = new Button { Text = "◀ Previous", AutoSize = true };
        private readonly Button _next = new Button { Text = "Next ▶", AutoSize = true };
        private readonly ToolStripStatusLabel _status = new ToolStripStatusLabel { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
        private readonly ContextMenuStrip _tableMenu = new ContextMenuStrip();

        private Database _db;
        private string _currentTable;
        private Statement _gridSource; // the query whose rows are in the grid (re-run for paging)
        private int _page;
        private bool _gridHasRowIds;

        public MainForm(string directory)
        {
            Text = "DataBaseModel";
            ClientSize = new Size(1100, 720);
            StartPosition = FormStartPosition.CenterScreen;
            BuildLayout();
            if (directory != null) OpenDatabase(directory);
            else SetStatus("Open a database folder with File → Open database.");
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            if (_db != null) _db.Dispose();
            base.OnFormClosed(e);
        }

        // ------------------------------------------------------------------ layout

        private void BuildLayout()
        {
            MenuStrip menu = new MenuStrip();
            ToolStripMenuItem file = new ToolStripMenuItem("&File");
            file.DropDownItems.Add("&Open database...", null, (s, e) => ChooseDatabase());
            file.DropDownItems.Add(new ToolStripSeparator());
            file.DropDownItems.Add("E&xit", null, (s, e) => Close());
            ToolStripMenuItem table = new ToolStripMenuItem("&Table");
            table.DropDownItems.Add("&New table...", null, (s, e) => NewTable());
            table.DropDownItems.Add("&Insert row...", null, (s, e) => InsertRow());
            table.DropDownItems.Add("&Delete selected rows", null, (s, e) => DeleteSelectedRows());
            table.DropDownItems.Add("Create inde&x...", null, (s, e) => CreateIndex());
            table.DropDownItems.Add(new ToolStripSeparator());
            table.DropDownItems.Add("Dro&p table", null, (s, e) => DropTable());
            ToolStripMenuItem tools = new ToolStripMenuItem("T&ools");
            tools.DropDownItems.Add("&Check database", null, (s, e) => CheckDatabase());
            tools.DropDownItems.Add("&Refresh", null, (s, e) => RefreshAll());
            menu.Items.Add(file);
            menu.Items.Add(table);
            menu.Items.Add(tools);
            MainMenuStrip = menu;

            _tableMenu.Items.Add("Insert row...", null, (s, e) => InsertRow());
            _tableMenu.Items.Add("Create index...", null, (s, e) => CreateIndex());
            _tableMenu.Items.Add("Drop table", null, (s, e) => DropTable());
            _tree.NodeMouseClick += (s, e) =>
            {
                if (e.Button == MouseButtons.Right) _tree.SelectedNode = e.Node;
            };
            _tree.AfterSelect += (s, e) => OnTreeSelect(e.Node);
            _tree.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Delete && _tree.SelectedNode != null && _tree.SelectedNode.Tag is string[] idx) DropIndex(idx[0]);
            };

            _grid.ColumnHeadersDefaultCellStyle.WrapMode = DataGridViewTriState.True;
            _grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize;
            _grid.ColumnHeadersDefaultCellStyle.Font = new Font(Font, FontStyle.Bold);

            _info.Columns.Add("Statistic", 160);
            _info.Columns.Add("Value", 420);

            Button run = new Button { Text = "Execute (F5)", AutoSize = true, Dock = DockStyle.Right };
            run.Click += (s, e) => ExecuteQuery();
            KeyPreview = true;
            KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.F5)
                {
                    ExecuteQuery();
                    e.Handled = true;
                }
            };

            _prev.Click += (s, e) => ShowPage(_page - 1);
            _next.Click += (s, e) => ShowPage(_page + 1);
            FlowLayoutPanel pager = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true };
            pager.Controls.Add(_prev);
            pager.Controls.Add(_next);
            pager.Controls.Add(_pageLabel);

            Panel gridPanel = new Panel { Dock = DockStyle.Fill };
            gridPanel.Controls.Add(_grid);
            gridPanel.Controls.Add(pager);

            Panel queryPanel = new Panel { Dock = DockStyle.Fill };
            queryPanel.Controls.Add(_query);
            queryPanel.Controls.Add(run);
            SplitContainer queryAndOutput = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Vertical };
            queryAndOutput.Panel1.Controls.Add(queryPanel);
            queryAndOutput.Panel2.Controls.Add(_output);

            SplitContainer gridAndQuery = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal };
            gridAndQuery.Panel1.Controls.Add(gridPanel);
            gridAndQuery.Panel2.Controls.Add(queryAndOutput);

            SplitContainer infoAndRest = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal };
            infoAndRest.Panel1.Controls.Add(_info);
            infoAndRest.Panel2.Controls.Add(gridAndQuery);

            SplitContainer main = new SplitContainer { Dock = DockStyle.Fill };
            Label browserTitle = new Label { Text = "Object browser", Dock = DockStyle.Top, BackColor = SystemColors.ActiveCaption, ForeColor = SystemColors.ActiveCaptionText, Padding = new Padding(3) };
            main.Panel1.Controls.Add(_tree);
            main.Panel1.Controls.Add(browserTitle);
            main.Panel2.Controls.Add(infoAndRest);

            StatusStrip status = new StatusStrip();
            status.Items.Add(_status);

            Controls.Add(main);
            Controls.Add(menu);
            Controls.Add(status);

            Load += (s, e) =>
            {
                main.SplitterDistance = 240;
                infoAndRest.SplitterDistance = 170;
                gridAndQuery.SplitterDistance = Math.Max(100, gridAndQuery.Height - 170);
                queryAndOutput.SplitterDistance = queryAndOutput.Width / 2;
            };
            UpdatePager(false);
        }

        // ------------------------------------------------------------------ database

        private void ChooseDatabase()
        {
            using (FolderBrowserDialog dialog = new FolderBrowserDialog { Description = "Database folder (a new folder creates an empty database)", UseDescriptionForTitle = true })
            {
                if (dialog.ShowDialog(this) == DialogResult.OK) OpenDatabase(dialog.SelectedPath);
            }
        }

        private void OpenDatabase(string directory)
        {
            try
            {
                Database db = Database.Open(directory);
                if (_db != null) _db.Dispose();
                _db = db;
                Text = "DataBaseModel - " + db.Directory;
                _output.Clear();
                string[] problems = db.StartupProblems;
                for (int i = 0; i < problems.Length; i++) Log("Warning: " + problems[i]);
                RefreshAll();
                SetStatus("Opened " + db.Directory + " (" + Text_(db.TableNames().Length) + " tables).");
            }
            catch (Exception ex)
            {
                ShowError("Cannot open the database", ex);
            }
        }

        private void RefreshAll()
        {
            if (_db == null) return;
            string selected = _currentTable;
            _tree.BeginUpdate();
            _tree.Nodes.Clear();
            string[] names = _db.TableNames();
            TreeNode toSelect = null;
            for (int i = 0; i < names.Length; i++)
            {
                TableSchema schema = _db.GetSchema(names[i]);
                TreeNode node = new TreeNode(names[i]) { Tag = names[i], ContextMenuStrip = _tableMenu };
                for (int k = 0; k < schema.IndexCount; k++)
                {
                    IndexDefinition index = schema.Index(k);
                    node.Nodes.Add(new TreeNode("index " + index.Name + " (" + index.Column + ")") { Tag = new[] { index.Name, names[i] }, ForeColor = Color.DimGray });
                }
                _tree.Nodes.Add(node);
                if (selected != null && T.EqualsIgnoreCase(selected, names[i])) toSelect = node;
            }
            _tree.ExpandAll();
            _tree.EndUpdate();
            if (toSelect != null) _tree.SelectedNode = toSelect;
            else ShowTable(null);
        }

        private void OnTreeSelect(TreeNode node)
        {
            if (node == null) return;
            string table = node.Tag as string ?? ((string[])node.Tag)[1];
            if (_currentTable != null && T.EqualsIgnoreCase(_currentTable, table) && _gridSource is SelectStatement) return;
            ShowTable(table);
        }

        private void ShowTable(string table)
        {
            _currentTable = table;
            _info.Items.Clear();
            if (table == null || _db == null || !_db.HasTable(table))
            {
                _currentTable = null;
                _grid.Columns.Clear();
                _gridSource = null;
                UpdatePager(false);
                return;
            }
            TableInfo info = _db.GetTableInfo(table);
            AddInfo("Table", info.Schema.Name);
            AddInfo("Schema", info.Schema.ToString());
            AddInfo("Rows", Text_(info.RowCount) + " (" + Text_(info.FreeSlots) + " free row slots)");
            AddInfo("Table size", T.FormatSize(info.DirectoryFileSize + info.DataFileSize) + " (" + T.FormatSize(info.FreeDataBytes) + " reusable)");
            long indexSize = 0;
            for (int i = 0; i < info.IndexFileSizes.Length; i++) indexSize += info.IndexFileSizes[i];
            AddInfo("Indexes size", T.FormatSize(indexSize));
            for (int i = 0; i < info.IndexNames.Length; i++)
                AddInfo("Index", info.IndexNames[i] + " (" + info.IndexColumns[i] + "), " + T.FormatSize(info.IndexFileSizes[i]));

            _gridSource = Parser.Parse("SELECT * FROM " + info.Schema.Name);
            ShowPage(0);
            SetStatus("Retrieving details on table " + info.Schema.Name + "... Done " + Text_(info.RowCount) + " rows.");
        }

        private void AddInfo(string name, string value) => _info.Items.Add(new ListViewItem(new[] { name, value }));

        // ------------------------------------------------------------------ grid paging

        /// <summary>Re-runs the grid query and shows one page; only that page is kept in memory.</summary>
        private void ShowPage(int page)
        {
            if (_gridSource == null || _db == null || page < 0) return;
            try
            {
                QueryResult result = _db.Execute(_gridSource);
                if (!result.HasRows) return;
                _grid.SuspendLayout();
                _grid.Rows.Clear();
                _grid.Columns.Clear();
                _gridHasRowIds = result.HasRowIds;
                if (_gridHasRowIds) _grid.Columns.Add("__row", "#");
                for (int i = 0; i < result.Columns.Length; i++)
                {
                    string header = result.Columns[i] + "\n" + DataTypes.Name(result.ColumnTypes[i]);
                    int col = _grid.Columns.Add("c" + Text_(i), header);
                    if (result.ColumnTypes[i] == DataType.Int)
                        _grid.Columns[col].DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
                }
                if (_gridHasRowIds) _grid.Columns[0].DefaultCellStyle.BackColor = SystemColors.Control;

                int skip = page * PageSize, index = 0;
                bool more = false;
                foreach (StoredRow row in result.Rows)
                {
                    if (index++ < skip) continue;
                    if (index > skip + PageSize)
                    {
                        more = true;
                        break;
                    }
                    object[] cells = new object[row.Values.Length + (_gridHasRowIds ? 1 : 0)];
                    int k = 0;
                    if (_gridHasRowIds) cells[k++] = row.RowId;
                    for (int c = 0; c < row.Values.Length; c++) cells[k++] = row.Values[c].ToString();
                    _grid.Rows.Add(cells);
                }
                _grid.ResumeLayout();
                if (page > 0 && _grid.Rows.Count == 0)
                {
                    ShowPage(page - 1);
                    return;
                }
                _page = page;
                _pageLabel.Text = _grid.Rows.Count == 0
                    ? "No rows"
                    : "Rows " + Text_(skip + 1) + "–" + Text_(skip + _grid.Rows.Count);
                _prev.Enabled = page > 0;
                _next.Enabled = more;
            }
            catch (DbException ex)
            {
                _grid.ResumeLayout();
                Log("Error: " + ex.Message);
                SetStatus("Error: " + ex.Message);
            }
        }

        private void UpdatePager(bool enabled)
        {
            _prev.Enabled = enabled;
            _next.Enabled = enabled;
            _pageLabel.Text = "";
        }

        // ------------------------------------------------------------------ query editor

        private void ExecuteQuery()
        {
            if (!EnsureDatabase()) return;
            string text = _query.SelectionLength > 0 ? _query.SelectedText : _query.Text;
            Statement[] statements;
            try
            {
                statements = Database.Parse(text);
            }
            catch (DbException ex)
            {
                Log("Error: " + ex.Message);
                SetStatus("Error: " + ex.Message);
                return;
            }
            bool changed = false;
            for (int i = 0; i < statements.Length; i++)
            {
                Statement st = statements[i];
                try
                {
                    if (st is SelectStatement || st is GetRowStatement)
                    {
                        _gridSource = st;
                        _info.Items.Clear();
                        AddInfo("Query", T.Strip(text));
                        ShowPage(0);
                        SetStatus("Query executed.");
                        continue;
                    }
                    QueryResult result = _db.Execute(st);
                    Log(result.Message);
                    SetStatus(FirstLine(result.Message));
                    if (!(st is TableInfoStatement || st is ShowTablesStatement || st is ExplainStatement)) changed = true;
                }
                catch (Exception ex)
                {
                    Log("Error: " + ex.Message);
                    SetStatus("Error: " + ex.Message);
                    break;
                }
            }
            if (changed)
            {
                Statement keep = _gridSource;
                bool showingQuery = keep != null && !(_currentTable != null && keep is SelectStatement s && s.Where == null && s.Columns == null);
                RefreshAll();
                if (showingQuery)
                {
                    _gridSource = keep;
                    ShowPage(_page);
                }
            }
        }

        // ------------------------------------------------------------------ table actions

        private void NewTable()
        {
            if (!EnsureDatabase()) return;
            string definition = Dialogs.AskText(this, "New table", "Definition:", "NewTable(Id:int, Name:string(50), Created:date default '01.01.2024')");
            if (definition != null) RunCommand("CREATE TABLE " + definition);
        }

        private void InsertRow()
        {
            string table = SelectedTable();
            if (table == null) return;
            string command = Dialogs.AskInsert(this, _db.GetSchema(table));
            if (command != null) RunCommand(command);
        }

        private void DeleteSelectedRows()
        {
            string table = SelectedTable();
            if (table == null) return;
            if (!_gridHasRowIds || _grid.SelectedRows.Count == 0 || !(_gridSource is SelectStatement sel) || !T.EqualsIgnoreCase(sel.Table, table))
            {
                MessageBox.Show(this, "Select rows of table " + table + " in the grid first.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            TextBuilder ids = new TextBuilder();
            for (int i = 0; i < _grid.SelectedRows.Count; i++)
            {
                if (i > 0) ids.Append(',');
                ids.Append(Text_((int)_grid.SelectedRows[i].Cells[0].Value));
            }
            if (MessageBox.Show(this, "Delete " + Text_(_grid.SelectedRows.Count) + " row(s) from " + table + "?", Text,
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                RunCommand("DELETE FROM " + table + " ROW " + ids);
        }

        private void CreateIndex()
        {
            string table = SelectedTable();
            if (table == null) return;
            string command = Dialogs.AskCreateIndex(this, _db.GetSchema(table));
            if (command != null) RunCommand(command);
        }

        private void DropIndex(string name)
        {
            if (MessageBox.Show(this, "Drop index " + name + "?", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                RunCommand("DROP INDEX " + name);
        }

        private void DropTable()
        {
            if (_tree.SelectedNode != null && _tree.SelectedNode.Tag is string[] index)
            {
                DropIndex(index[0]);
                return;
            }
            string table = SelectedTable();
            if (table == null) return;
            if (MessageBox.Show(this, "Drop table " + table + " and all its data?", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes)
                RunCommand("DROP TABLE " + table);
        }

        private void CheckDatabase()
        {
            if (!EnsureDatabase()) return;
            try
            {
                CheckReport report = _db.Check();
                Log(report.ToString());
                SetStatus(report.IsOk ? "Check finished: no damaged data found." : "Check finished: damaged data was found.");
                Dialogs.ShowText(this, "Check database", report.ToString());
                if (report.Repairs.Length > 0) RefreshAll();
            }
            catch (Exception ex)
            {
                ShowError("Check failed", ex);
            }
        }

        /// <summary>Executes one command through the API, logs the result and refreshes the views.</summary>
        private void RunCommand(string command)
        {
            Log("> " + command);
            try
            {
                QueryResult result = _db.Execute(command);
                Log(result.Message);
                SetStatus(FirstLine(result.Message));
            }
            catch (Exception ex)
            {
                Log("Error: " + ex.Message);
                ShowError("The command failed", ex);
            }
            int page = _page;
            RefreshAll();
            if (_gridSource != null && page > 0) ShowPage(page);
        }

        // ------------------------------------------------------------------ helpers

        private string SelectedTable()
        {
            if (!EnsureDatabase()) return null;
            if (_currentTable == null)
            {
                MessageBox.Show(this, "Select a table in the object browser first.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return null;
            }
            return _currentTable;
        }

        private bool EnsureDatabase()
        {
            if (_db != null) return true;
            ChooseDatabase();
            return _db != null;
        }

        private void Log(string message)
        {
            if (message == null) return;
            _output.AppendText(Dialogs.WithWindowsNewLines(message) + "\r\n");
        }

        private void SetStatus(string text) => _status.Text = text;

        private void ShowError(string title, Exception ex)
        {
            SetStatus("Error: " + ex.Message);
            MessageBox.Show(this, ex.Message, title, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }

        private static string FirstLine(string s)
        {
            if (s == null) return "";
            for (int i = 0; i < s.Length; i++)
                if (s[i] == '\n') return T.Slice(s, 0, i);
            return s;
        }

        private static string Text_(long n) => T.FromLong(n);
    }
}
