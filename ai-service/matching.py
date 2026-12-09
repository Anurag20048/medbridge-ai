"""Synthetic identity comparison. Scores are for review prioritization."""
import re
import unicodedata

from rapidfuzz.distance import JaroWinkler
from pydantic import BaseModel, Field


class Person(BaseModel):
    given: str = Field(max_length=250)
    family: str = Field(max_length=250)
    birth: str = Field(max_length=8)


class Candidate(Person):
    id: str = Field(max_length=64)


class MatchRequest(Person):
    candidates: list[Candidate] = Field(max_length=50)


def normalize(text: str) -> str:
    text = unicodedata.normalize("NFKD", text.casefold())
    return " ".join(re.findall(r"[^\W_]+", "".join(c for c in text if not unicodedata.combining(c))))


def similarity(left: str, right: str) -> float:
    left, right = normalize(left), normalize(right)
    return JaroWinkler.normalized_similarity(left, right) if left and right else 0.0


def compare(left: Person, right: Person) -> list[float]:
    return [
        similarity(left.given, right.given),
        similarity(left.family, right.family),
        float(bool(left.birth and right.birth and left.birth == right.birth)),
        float(not all([left.given, left.family, right.given, right.family])),
    ]
