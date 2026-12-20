#nullable enable
using System;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace Crossing
{
    // Client-local files only. The host receives a validated RidgeConfig, never
    // a path, a saved name or a preference. Call at setup and on explicit actions.
    public sealed partial class RidgePresets
    {
        public const int NameLength = 24;
        private const int MaxBytes = RidgeConfig.MaxTextLength, LastSlot = 99999999;
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        private readonly string folder;
        private readonly RidgeConfig standard;
        public string EditablePath => Path.Combine(folder, "rules.txt");
        private string DefaultPath => Path.Combine(folder, "default.txt");

        private static readonly string Help =
            "Ridge match settings\n\n" +
            $"Edit rules.txt in a plain text editor and save as UTF-8 ({MaxBytes / 1024} KiB maximum).\n" +
            "Keep the version and each key exactly once. Change only the numbers.\n" +
            "Lines starting with # are comments. Use the ranges and steps shown.\n\n" +
            "Before starting a game, open Admin with F2 and choose Load rules.txt.\n" +
            "Check the displayed values. The game rejects incomplete or invalid files.\n" +
            "Loading stages rules for your next solo or hosted game. It never changes a running match.\n" +
            "Earlier presets keep their original limits. Use Standard to start from current limits.\n" +
            "Review the CU and FS groups for faction units, support buildings and site limits.\n" +
            "Choose a coastal chart for docks and ships. Changing a preset keeps the current shoreline.\n" +
            "During solo play, lower limits keep existing sites and paid orders. Each side has its own allowance.\n" +
            "Save a named copy to keep a numbered revision. Reusing a name adds a new revision.\n" +
            "To edit an older copy, copy its settings into rules.txt and load the file again.\n" +
            "Leave the numbered files intact so you can return to them.\n\n" +
            "Choose Set as my default in Admin to keep settings between launches.\n" +
            "The game stores that choice in default.txt, separately from your edits.\n" +
            "Choose Reset my default to restore Standard for future games.\n" +
            "Joining another host uses that host's rules and leaves your choices here unchanged.\n";

        public RidgePresets(string absoluteFolder, bool worldScale = false)
        {
            if (string.IsNullOrWhiteSpace(absoluteFolder) || !Path.IsPathRooted(absoluteFolder))
                throw new ArgumentException("An absolute local settings folder is required.", nameof(absoluteFolder));
            folder = Path.GetFullPath(absoluteFolder);
            standard = worldScale ? RidgeConfig.Standard : RidgeConfig.Default;
        }

        public static bool ValidCharacter(char c) =>
            char.IsLetterOrDigit(c) || c == ' ' || c == '-' || c == '_' || c == '.';

        private static bool ValidTitle(string title)
        {
            if (string.IsNullOrWhiteSpace(title) || title.Length > NameLength || title != title.Trim()) return false;
            bool named = false;
            foreach (char c in title)
            {
                if (!ValidCharacter(c)) return false;
                if (char.IsLetterOrDigit(c)) named = true;
            }
            return named;
        }

        public bool TryBoot(out RidgeConfig rules, out string error)
        {
            rules = standard;
            error = "";
            try
            {
                PrepareFolder();
                if (!File.Exists(EditablePath)) Seed(EditablePath, Export(rules));
                Seed(Path.Combine(folder, "README.txt"), Help);
                // Missing is the first-run case. Corrupt or inaccessible is not.
                try { return Parse(DefaultPath, out rules, out error); }
                catch (FileNotFoundException) { return true; }
            }
            catch (Exception e) when (FileError(e))
            {
                error = "Cannot load RidgeRules. Check the folder and default.txt.";
                return false;
            }
        }

        public bool TryReadEditable(out RidgeConfig rules, out string error)
        {
            rules = RidgeConfig.Default;
            try
            {
                CheckFolder();
                return Parse(EditablePath, out rules, out error);
            }
            catch (Exception e) when (FileError(e))
            {
                error = $"Check rules.txt access, UTF-8 encoding and the {MaxBytes / 1024} KiB limit.";
                return false;
            }
        }

        public bool TrySetDefault(RidgeConfig rules, out string error)
        {
            error = "";
            try
            {
                PrepareFolder();
                Publish(DefaultPath, Export(rules), replace: true);
                return true;
            }
            catch (Exception e) when (FileError(e))
            {
                error = "Cannot save the personal default. Check RidgeRules access.";
                return false;
            }
        }

        public bool TryResetDefault(out string error) => TrySetDefault(standard, out error);

        public bool TrySave(string title, RidgeConfig rules, out int slot, out string error)
        {
            slot = 0;
            error = "";
            if (!ValidTitle(title))
            {
                error = "Use a name of up to 24 characters including a letter or digit.";
                return false;
            }
            try
            {
                PrepareFolder();
                int next = Latest() + 1;
                if (next > LastSlot) { error = "The local revision list is full."; return false; }
                string body = Header(next) + title + "\n" + Export(rules);
                Publish(RevisionPath(next), Checksum(body) + body, replace: false);
                slot = next;
                return true;
            }
            catch (Exception e) when (FileError(e))
            {
                error = "Cannot add a revision. Check RidgeRules access and retry.";
                return false;
            }
        }

        public bool TryRead(int slot, out int last, out string title, out RidgeConfig rules, out string error)
        {
            last = 0;
            title = "";
            rules = RidgeConfig.Default;
            error = "This revision is missing or changed. Check the numbered file.";
            try
            {
                CheckFolder();
                last = Latest();
                if (slot < 0 || slot > last) return false;
                if (last == 0) { error = "Use Save as to create your first local copy."; return false; }
                if (slot == 0) slot = last;
                string text = Read(RevisionPath(slot));
                int start = text.IndexOf('\n') + 1;
                if (start == 0) return false;
                string body = text.Substring(start);
                string header = Header(slot);
                if (!body.StartsWith(header, StringComparison.Ordinal) ||
                    text.Substring(0, start) != Checksum(body)) return false;
                int end = body.IndexOf('\n', header.Length);
                if (end < 0) return false;
                string name = body.Substring(header.Length, end - header.Length);
                if (!ValidTitle(name) ||
                    !RidgeConfig.TryImportText(body.Substring(end + 1), out rules, out error)) return false;
                title = name;
                return true;
            }
            catch (Exception e) when (FileError(e)) { return false; }
        }

        internal static bool Parse(string path, out RidgeConfig rules, out string error) =>
            RidgeConfig.TryImportText(Read(path), out rules, out error);

        private static string Export(RidgeConfig rules)
        {
            if (rules == null) throw new IOException();
            string text = rules.ExportText();
            if (!RidgeConfig.TryImportText(text, out var copy, out _) || !copy.Equals(rules))
                throw new IOException();
            return text;
        }

        // Only internal sequence numbers enter paths. Existing revisions are
        // never replaced. The digest catches accidental edits, not authorization.
        private static string Number(int slot) => slot.ToString("D8", CultureInfo.InvariantCulture);
        private string RevisionPath(int slot) => Path.Combine(folder, Number(slot) + ".txt");
        private static string Header(int slot) => "# Local revision " + Number(slot) + "\n# Name ";
        private static string Checksum(string body)
        {
            using var sha = SHA256.Create();
            return "# SHA256 " + BitConverter.ToString(sha.ComputeHash(Utf8.GetBytes(body))).Replace("-", "") + "\n";
        }

        private int Latest()
        {
            int last = 0;
            foreach (string file in Directory.EnumerateFiles(folder, "????????.txt"))
            {
                string name = Path.GetFileNameWithoutExtension(file);
                if (name.Length == 8 && int.TryParse(name, NumberStyles.None,
                    CultureInfo.InvariantCulture, out int n)) last = Math.Max(last, n);
            }
            return last;
        }

        private void PrepareFolder()
        {
            Directory.CreateDirectory(folder);
            CheckFolder();
        }

        private void CheckFolder()
        {
            if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0)
                throw new IOException();
        }

        private static bool FileError(Exception e) =>
            e is IOException or UnauthorizedAccessException or DecoderFallbackException or
            System.Security.SecurityException or NotSupportedException or CryptographicException;

        private static string Read(string path)
        {
            if ((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                throw new IOException();
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            // Bound the actual read even if an external editor changes the file.
            if (file.Length > MaxBytes) throw new IOException();
            var bytes = new byte[MaxBytes + 1];
            int count = 0, n;
            while ((n = file.Read(bytes, count, bytes.Length - count)) != 0)
            {
                count += n;
                if (count > MaxBytes) throw new IOException();
            }
            int offset = count >= 3 && bytes[0] == 0xef && bytes[1] == 0xbb && bytes[2] == 0xbf ? 3 : 0;
            return Utf8.GetString(bytes, offset, count - offset);
        }

        private void Seed(string path, string text)
        {
            if (File.Exists(path)) return;
            try { Publish(path, text, replace: false); }
            catch (IOException) when (File.Exists(path)) { } // Another local client seeded it first.
        }

        // Same-directory, exclusive staging. Verify bytes before publishing.
        // File.Move refuses collisions. Only the explicit default can be replaced.
        private void Publish(string path, string text, bool replace)
        {
            string staging = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".tmp");
            byte[] bytes = Utf8.GetBytes(text);
            if (bytes.Length > MaxBytes) throw new IOException();
            bool created = false;
            try
            {
                using (var file = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    created = true;
                    file.Write(bytes, 0, bytes.Length);
                    file.Flush(true);
                }
                if (Read(staging) != text) throw new IOException();
                if (replace && File.Exists(path))
                {
                    if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                        throw new IOException();
                    File.Replace(staging, path, null);
                }
                else File.Move(staging, path);
                created = false;
            }
            finally
            {
                if (created) File.Delete(staging);
            }
        }
    }
}
