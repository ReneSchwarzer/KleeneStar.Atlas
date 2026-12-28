using System.IO.Compression;
using System.Text;

namespace KleeneStar.Import.Atlas.Test.Fixture
{
    /// <summary>
    /// A folder of its own with backups, which goes away with the test.
    /// </summary>
    internal sealed class BackupFolder : IDisposable
    {
        /// <summary>
        /// Gets the path.
        /// </summary>
        public string Path { get; } = Directory.CreateTempSubdirectory("atlas").FullName;

        /// <summary>
        /// Writes a ZIP file.
        /// </summary>
        /// <param name="name">The name.</param>
        /// <param name="files">The files in it.</param>
        public void Zip(string name, params (string Name, string Content)[] files)
        {
            using var zip = ZipFile.Open(System.IO.Path.Combine(Path, name), ZipArchiveMode.Create);

            foreach (var (file, content) in files)
            {
                using var stream = zip.CreateEntry(file).Open();

                stream.Write(Encoding.UTF8.GetBytes(content));
            }
        }

        /// <summary>
        /// Writes a file.
        /// </summary>
        /// <param name="name">The path below the folder.</param>
        /// <param name="content">The content.</param>
        public void File(string name, string content)
        {
            var path = System.IO.Path.Combine(Path, name);

            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path));
            System.IO.File.WriteAllText(path, content);
        }

        /// <summary>
        /// Removes the folder.
        /// </summary>
        public void Dispose()
        {
            Directory.Delete(Path, true);
        }
    }
}
