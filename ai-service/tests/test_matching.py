from matching import Person, compare, normalize
from train import group


def test_normalization_and_missing_values():
    assert normalize("  Éloïse, Dupont  ") == "eloise dupont"
    person = Person(given="", family="", birth="")
    assert compare(person, person) == [0, 0, 0, 1]


def test_synthetic_groups_are_seeded_and_balanced():
    first = group(42, 10)
    assert first == group(42, 10)
    assert first != group(41, 10)
    assert sum(first[1]) == 10
