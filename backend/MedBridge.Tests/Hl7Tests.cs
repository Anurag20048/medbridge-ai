using MedBridge;

namespace MedBridge.Tests;

public class Hl7Tests
{
    [Fact]
    public void ReadsEventAndDelimiters()
    {
        const string source = "MSH*^~\\&*SIM*LOCAL*MED*LOCAL*20261209**ADT^A04^ADT_A01*id*P*2.5\rPID*1**ABC**Fable^Zora\\F\\Junior**19920712\r";
        var message = new Hl7(source);
        message.Validate();
        Assert.Equal("ADT^A04", message.Type);
        Assert.Equal("id", message.Control);
        Assert.Equal("Zora*Junior", message.Part(message.Row("PID"), 5, 1));
    }

    [Theory]
    [InlineData("20260230")]
    [InlineData("1992-07-12")]
    public void RejectsInvalidBirthDates(string birth)
    {
        var message = new Hl7($"MSH|^~\\&|SIM|LOCAL|MED|LOCAL|20261209||ADT^A04|id|P|2.5\rPID|1||ABC||Fable^Zora||{birth}\r");
        Assert.Throws<FormatException>(message.Validate);
    }

    [Fact]
    public void AcknowledgementCarriesControlId()
    {
        Assert.Contains("\rMSA|AA|control-id\r", Hl7.Ack("control-id", "AA"));
    }

    [Fact]
    public void AuditHashDetectsFieldModification()
    {
        var entry = new Audit { Org = "test", Actor = "reviewer", Action = "created" };
        var hash = entry.CalculateHash();
        entry.Action = "removed";
        Assert.NotEqual(hash, entry.CalculateHash());
    }
}
