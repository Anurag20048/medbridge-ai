"""Generate synthetic HL7 messages. All identifiers and people are fictional."""
from datetime import datetime, timezone
from uuid import uuid4


def header(message_type, control):
    timestamp = datetime.now(timezone.utc).strftime("%Y%m%d%H%M%S")
    return f"MSH|^~\\&|SIM|MEDBRIDGE|LOCAL|LOCAL|{timestamp}||{message_type}|{control}|P|2.5"


def ehr(external, control=None, given="Zora", family="Fable", birth="19920712", event="A04"):
    rows = [header("ADT^" + event, control or uuid4().hex), f"PID|1||{external}||{family}^{given}||{birth}"]
    if event in {"A01", "A02", "A03"}:
        rows.append("PV1|1|I")
    return "\r".join(rows) + "\r"


def laboratory(external, authority, control=None):
    return "\r".join([
        header("ORU^R01", control or uuid4().hex),
        f"PID|1||{external}^^^{authority}",
        "OBR|1|||24323-8^Synthetic lab panel^LN",
        "OBX|1|NM|2345-7^Synthetic glucose result^LN||94|mg/dL|||||F",
    ]) + "\r"


def appointment(external, authority, control=None):
    return "\r".join([
        header("SIU^S12", control or uuid4().hex),
        f"SCH|{uuid4().hex}", f"PID|1||{external}^^^{authority}",
    ]) + "\r"
