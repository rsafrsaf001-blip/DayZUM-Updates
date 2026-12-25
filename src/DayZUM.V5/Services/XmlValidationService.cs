using System.Xml;
using DayZUM.V5.Models;

namespace DayZUM.V5.Services;

public sealed class XmlValidationService
{
    public async Task<XmlValidationResult> ValidateFileAsync(string path, CancellationToken cancellationToken = default)
    {
        if (!File.Exists(path)) return new(false, "The XML file does not exist.");
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            Async = true,
            MaxCharactersFromEntities = 0,
            MaxCharactersInDocument = 64L * 1024 * 1024,
            IgnoreComments = false
        };
        try
        {
            using var reader = XmlReader.Create(path, settings);
            while (await reader.ReadAsync().WaitAsync(cancellationToken)) { }
            return new(true, "The XML structure is valid.");
        }
        catch (XmlException ex) { return new(false, ex.Message, ex.LineNumber, ex.LinePosition); }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { return new(false, ex.Message); }
    }
}
