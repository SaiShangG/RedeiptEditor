using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace ReportBuilderRuntime
{
    public sealed class ReportDefinitionRepository
    {
        private readonly string directory;
        private readonly object gate = new object();

        public ReportDefinitionRepository(string directory)
        {
            this.directory = Path.GetFullPath(directory);
            Directory.CreateDirectory(this.directory);
        }

        public IReadOnlyList<ReportDefinition> LoadAll(Action<string, Exception> onInvalidFile)
        {
            lock (gate)
            {
                var definitions = new List<ReportDefinition>();
                foreach (string file in Directory.EnumerateFiles(directory, "*.json").OrderBy(p => p, StringComparer.Ordinal))
                {
                    try
                    {
                        var definition = ReportJson.Read(File.ReadAllText(file, Encoding.UTF8));
                        definition.ValidateShape();
                        ReportDefinition.Require(Path.GetFileNameWithoutExtension(file) == definition.ReportId.ToString("N"),
                            "The report identity does not match its filename.");
                        definitions.Add(definition);
                    }
                    catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException
                        || exception is JsonException || exception is InvalidOperationException)
                    {
                        onInvalidFile(file, exception);
                    }
                }
                return definitions;
            }
        }

        public void Delete(Guid reportId, int expectedRevision)
        {
            ReportDefinition.Require(reportId != Guid.Empty && expectedRevision > 0, "Only a saved report can be deleted.");
            lock (gate)
            {
                string destination = Path.Combine(directory, reportId.ToString("N") + ".json");
                using (var writerLock = new FileStream(destination + ".lock", FileMode.OpenOrCreate,
                    FileAccess.ReadWrite, FileShare.None))
                {
                    ReportDefinition.Require(File.Exists(destination), "This report was deleted. Reopen the report list.");
                    var current = ReportJson.Read(File.ReadAllText(destination, Encoding.UTF8));
                    current.ValidateShape();
                    ReportDefinition.Require(current.ReportId == reportId && current.Revision == expectedRevision,
                        "This report was changed by another session. Reopen it before deleting.");
                    File.Delete(destination);
                }
            }
        }

        public ReportDefinition Save(ReportDefinition definition)
        {
            definition.ValidateShape();
            lock (gate)
            {
                string destination = Path.Combine(directory, definition.ReportId.ToString("N") + ".json");
                using (var writerLock = new FileStream(destination + ".lock", FileMode.OpenOrCreate,
                    FileAccess.ReadWrite, FileShare.None))
                {
                    bool exists = File.Exists(destination);
                    int currentRevision = exists ? ReportJson.Read(File.ReadAllText(destination, Encoding.UTF8)).Revision : 0;
                    ReportDefinition.Require(definition.Revision == currentRevision && (exists || definition.Revision == 0),
                        "This report was changed by another session. Reopen it before saving.");
                    var saved = ReportJson.Clone(definition);
                    saved.Revision = checked(currentRevision + 1);
                    string temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    try
                    {
                        byte[] content = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(saved, ReportJson.Options));
                        using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                        {
                            stream.Write(content, 0, content.Length);
                            stream.Flush(true);
                        }
                        if (exists)
                            File.Replace(temporary, destination, null);
                        else
                            File.Move(temporary, destination);
                    }
                    finally
                    {
                        if (File.Exists(temporary))
                            File.Delete(temporary);
                    }
                    return saved;
                }
            }
        }
    }
}
