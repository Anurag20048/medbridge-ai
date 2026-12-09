using System.Globalization;

namespace MedBridge;

public sealed class Hl7
{
    private static readonly HashSet<string> Supported =
        ["ADT^A01", "ADT^A02", "ADT^A03", "ADT^A04", "ADT^A08", "ORM^O01", "ORU^R01", "SIU^S12"];
    private readonly string[][] rows;
    private readonly char fieldSeparator;
    private readonly char componentSeparator;
    private readonly char escapeSeparator;

    public Hl7(string raw)
    {
        if (raw.Length < 8 || !raw.StartsWith("MSH", StringComparison.Ordinal))
            throw new FormatException("The message must begin with an MSH segment.");
        fieldSeparator = raw[3];
        rows = raw.Replace("\r\n", "\r").Replace('\n', '\r')
            .Split('\r', StringSplitOptions.RemoveEmptyEntries).Select(row => row.Split(fieldSeparator)).ToArray();
        var encoding = rows[0].ElementAtOrDefault(1) ?? "";
        if (encoding.Length < 4 || encoding.Take(4).Append(fieldSeparator).Distinct().Count() != 5)
            throw new FormatException("MSH-2 must declare distinct encoding characters.");
        componentSeparator = encoding[0];
        escapeSeparator = encoding[2];
        Type = string.Join('^', Get(rows[0], 9).Split(componentSeparator).Take(2));
        Control = Get(rows[0], 10);
        Version = Get(rows[0], 12);
    }

    public string Type { get; }
    public string Control { get; }
    public string Version { get; }

    public IEnumerable<string[]> Rows(string segment) => rows.Where(row => row[0] == segment);
    public string[] Row(string segment) => Rows(segment).FirstOrDefault() ?? [];
    public string Get(string[] row, int index) =>
        row.ElementAtOrDefault(row.ElementAtOrDefault(0) == "MSH" ? index - 1 : index) ?? "";

    public string Part(string[] row, int field, int component = 0)
    {
        var content = Get(row, field).Split(componentSeparator).ElementAtOrDefault(component) ?? "";
        return content.Replace($"{escapeSeparator}F{escapeSeparator}", fieldSeparator.ToString())
            .Replace($"{escapeSeparator}S{escapeSeparator}", componentSeparator.ToString())
            .Replace($"{escapeSeparator}E{escapeSeparator}", escapeSeparator.ToString());
    }

    public void Validate()
    {
        if (!Supported.Contains(Type)) throw new FormatException("Unsupported message type.");
        if (Control.Length is < 1 or > 100 || Control.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not '-' and not '_' and not '.'))
            throw new FormatException("Invalid MSH-10 message control ID.");
        if (Version is not ("2.3" or "2.4" or "2.5" or "2.5.1" or "2.6"))
            throw new FormatException("Unsupported HL7 version.");
        Require("PID", 3);
        var birth = Part(Row("PID"), 7);
        if (birth.Length > 0 && !DateOnly.TryParseExact(birth, "yyyyMMdd", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out _))
            throw new FormatException("PID-7 must be a valid date in YYYYMMDD format.");
        if (Type is "ADT^A01" or "ADT^A02" or "ADT^A03") Require("PV1", 2);
        if (Type == "ORM^O01") { Require("ORC", 1); Require("OBR", 4); }
        if (Type == "ORU^R01")
        {
            Require("OBR", 4);
            foreach (var observation in Rows("OBX"))
            {
                if (Part(observation, 3).Length == 0 || Get(observation, 5).Length == 0)
                    throw new FormatException("OBX-3 and OBX-5 are required.");
                if (Get(observation, 2) == "NM" && !decimal.TryParse(Get(observation, 5),
                    NumberStyles.Float, CultureInfo.InvariantCulture, out _))
                    throw new FormatException("OBX-5 must be numeric for NM observations.");
            }
            Require("OBX", 3);
        }
        if (Type == "SIU^S12") Require("SCH", 1);
    }

    private void Require(string segment, int field)
    {
        if (string.IsNullOrWhiteSpace(Part(Row(segment), field)))
            throw new FormatException($"{segment}-{field} is required.");
    }

    public static string Ack(string control, string status) =>
        $"MSH|^~\\&|MedBridge|Local|||{DateTime.UtcNow:yyyyMMddHHmmss}||ACK|{Guid.NewGuid():N}|P|2.5\rMSA|{status}|{control}\r";
}
