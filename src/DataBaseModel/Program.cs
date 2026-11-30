using System;
using System.IO;
using DataBaseModel.Sql;
using DataBaseModel.Util;

namespace DataBaseModel.Cli
{
    /// <summary>
    /// Command line front end.
    ///   DataBaseModel &lt;database-dir&gt;                   interactive mode
    ///   DataBaseModel &lt;database-dir&gt; &lt;command ...&gt;     executes one or more commands (separated by ';')
    ///   DataBaseModel &lt;database-dir&gt; -f &lt;script-file&gt;  executes the commands in a file
    /// </summary>
    internal static class Program
    {
        private static int Main(string[] args)
        {
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            Console.InputEncoding = System.Text.Encoding.UTF8;

            if (args.Length == 0 || IsHelpFlag(args[0]))
            {
                PrintUsage();
                return args.Length == 0 ? 1 : 0;
            }

            Database db;
            try
            {
                db = Database.Open(args[0]);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("Cannot open the database: " + ex.Message);
                return 2;
            }

            using (db)
            {
                ReportStartupProblems(db);

                // --check: full verification of the stored data before anything else.
                if (args.Length > 1 && Text.Equals(args[1], "--check"))
                {
                    bool ok;
                    try
                    {
                        CheckReport report = db.Check();
                        Console.WriteLine(report.ToString());
                        ok = report.IsOk;
                    }
                    catch (Exception ex)
                    {
                        Console.Error.WriteLine("Error: " + ex.Message);
                        ok = false;
                    }
                    string[] rest = new string[args.Length - 1];
                    rest[0] = args[0];
                    for (int i = 2; i < args.Length; i++) rest[i - 1] = args[i];
                    args = rest;
                    if (args.Length == 1) return ok ? 0 : 4;
                }

                if (args.Length == 1) return Interactive(db);
                if (Text.Equals(args[1], "-f"))
                {
                    if (args.Length != 3)
                    {
                        PrintUsage();
                        return 1;
                    }
                    string script;
                    try
                    {
                        script = File.ReadAllText(args[2]);
                    }
                    catch (Exception ex)
                    {
                        Console.Error.WriteLine("Cannot read the script: " + ex.Message);
                        return 2;
                    }
                    return RunScript(db, script, true) ? 0 : 3;
                }

                // The remaining arguments form the command.
                TextBuilder command = new TextBuilder();
                for (int i = 1; i < args.Length; i++)
                {
                    if (i > 1) command.Append(' ');
                    command.Append(args[i]);
                }
                return RunScript(db, command.ToString(), false) ? 0 : 3;
            }
        }

        private static void ReportStartupProblems(Database db)
        {
            string[] problems = db.StartupProblems;
            for (int i = 0; i < problems.Length; i++) Console.Error.WriteLine("Warning: " + problems[i]);
        }

        /// <summary>Executes the commands of a script; returns false if a command failed.</summary>
        private static bool RunScript(Database db, string script, bool echo)
        {
            Statement[] statements;
            try
            {
                statements = Database.Parse(script);
            }
            catch (DbException ex)
            {
                Console.Error.WriteLine("Error: " + ex.Message);
                return false;
            }
            bool ok = true;
            for (int i = 0; i < statements.Length; i++)
            {
                if (!ExecuteAndPrint(db, statements[i])) ok = false;
                if (echo && i + 1 < statements.Length) Console.WriteLine();
            }
            return ok;
        }

        private static bool ExecuteAndPrint(Database db, Statement statement)
        {
            try
            {
                ResultPrinter.Print(db.Execute(statement), Console.Out);
                return true;
            }
            catch (DbException ex)
            {
                Console.Error.WriteLine("Error: " + ex.Message);
                return false;
            }
            catch (Exception ex)
            {
                // Any unexpected failure is reported, the program keeps running.
                Console.Error.WriteLine("Internal error: " + ex.Message);
                return false;
            }
        }

        private static int Interactive(Database db)
        {
            Console.WriteLine("DataBaseModel - database '" + db.Directory + "' with "
                + Text.FromLong(db.TableNames().Length) + " table(s).");
            Console.WriteLine("Type HELP for the list of commands, EXIT to quit.");
            TextBuilder buffer = new TextBuilder();
            while (true)
            {
                Console.Write(buffer.Length == 0 ? "db> " : "..> ");
                string line = Console.ReadLine();
                if (line == null) break;
                if (buffer.Length == 0)
                {
                    string word = Text.ToUpper(Text.Strip(line));
                    if (Text.Equals(word, "EXIT") || Text.Equals(word, "QUIT")) break;
                    if (Text.Equals(word, "HELP"))
                    {
                        PrintHelp();
                        continue;
                    }
                    if (word.Length == 0) continue;
                }
                buffer.Append(line).Append('\n');
                string text = buffer.ToString();
                if (!IsComplete(text)) continue;
                buffer.Clear();
                RunScript(db, text, false);
            }
            return 0;
        }

        /// <summary>A command spanning several lines continues while a parenthesis or quote is open.</summary>
        private static bool IsComplete(string text)
        {
            int depth = 0;
            char quote = '\0';
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (quote != '\0')
                {
                    if (c == quote) quote = '\0';
                }
                else if (c == '\'' || c == '"') quote = c;
                else if (c == '(') depth++;
                else if (c == ')') depth--;
            }
            return depth <= 0 && quote == '\0';
        }

        private static bool IsHelpFlag(string s) => Text.Equals(s, "-h") || Text.Equals(s, "--help") || Text.Equals(s, "/?");

        private static void PrintUsage()
        {
            Console.WriteLine("Usage:");
            Console.WriteLine("  DataBaseModel <database-dir>                    interactive mode");
            Console.WriteLine("  DataBaseModel <database-dir> <command>          execute commands (separated by ';')");
            Console.WriteLine("  DataBaseModel <database-dir> -f <script-file>   execute the commands in a file");
            Console.WriteLine("  DataBaseModel <database-dir> --check [...]      verify all stored data first");
            Console.WriteLine();
            PrintHelp();
        }

        private static void PrintHelp()
        {
            Console.WriteLine("Commands:");
            Console.WriteLine("  CREATE TABLE T(Id:int, Name:string(50), BirthDate:date default '01.01.2022')");
            Console.WriteLine("  DROP TABLE T");
            Console.WriteLine("  TABLEINFO T");
            Console.WriteLine("  SHOW TABLES");
            Console.WriteLine("  INSERT INTO T(Id, Name) VALUES (1, 'Ivan') [, (2, 'Angel') ...]");
            Console.WriteLine("  GET ROW 1,2,5-8 FROM T");
            Console.WriteLine("  DELETE FROM T ROW 1,2");
            Console.WriteLine("  DELETE FROM T WHERE <condition>");
            Console.WriteLine("  SELECT [DISTINCT] *|col, ... FROM T [WHERE <condition>] [ORDER BY col [ASC|DESC], ...]");
            Console.WriteLine("  CREATE INDEX I ON T (col)");
            Console.WriteLine("  DROP INDEX I");
            Console.WriteLine("  EXPLAIN SELECT ... | EXPLAIN DELETE ...");
            Console.WriteLine("  CHECK [TABLE T]");
            Console.WriteLine("Conditions: =, <>, !=, <, <=, >, >=, AND, OR, NOT and parentheses.");
        }
    }
}
