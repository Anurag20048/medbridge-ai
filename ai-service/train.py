"""Train and evaluate a reproducible CPU model on independent synthetic groups."""
import argparse
import json
import random
import time
from pathlib import Path

import joblib
from sklearn.linear_model import LogisticRegression
from sklearn.metrics import average_precision_score, brier_score_loss, confusion_matrix, precision_recall_fscore_support, roc_auc_score

from matching import Person, compare


def group(seed: int, count: int):
    rng = random.Random(seed)
    features, labels = [], []
    for index in range(count):
        given = "".join(rng.choices("abcdefghilmnoprstvw", k=rng.randrange(4, 10)))
        family = "".join(rng.choices("abcdefghilmnoprstvw", k=rng.randrange(5, 10)))
        birth = f"19{rng.randrange(60, 99)}{rng.randrange(1, 13):02}{rng.randrange(1, 29):02}"
        original = Person(given=given, family=family, birth=birth)
        variant = original.model_copy(update={"given": given if index % 3 == 0 else given[:-1],
                                              "family": family if index % 7 else ""})
        negative = original.model_copy(update={"given": given[:2] + "".join(rng.choices("abcdefghilmnoprstvw", k=5)),
                                               "family": family if index % 3 else family[::-1]})
        features.extend([compare(original, variant), compare(original, negative)])
        labels.extend([1, 0])
    return features, labels


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--model", type=Path, default=Path("matcher.joblib"))
    parser.add_argument("--report", type=Path, default=Path("model-evaluation.json"))
    options = parser.parse_args()
    train_x, train_y = group(764, 2000)
    valid_x, valid_y = group(337, 500)
    test_x, test_y = group(211, 500)
    candidates = [LogisticRegression(C=value).fit(train_x, train_y) for value in (0.1, 1.0, 10.0)]
    model = min(candidates, key=lambda candidate: brier_score_loss(valid_y, candidate.predict_proba(valid_x)[:, 1]))
    started = time.perf_counter()
    scores = model.predict_proba(test_x)[:, 1]
    latency = (time.perf_counter() - started) * 1000 / len(test_y)
    predictions = scores >= 0.65
    precision, recall, f1, _ = precision_recall_fscore_support(test_y, predictions, average="binary")
    tn, fp, fn, tp = confusion_matrix(test_y, predictions).ravel().tolist()
    report = dict(model="synthetic-logistic-v1", examples=len(test_y), threshold=0.65, C=model.C,
                  precision=precision, recall=recall, f1=f1, roc_auc=roc_auc_score(test_y, scores),
                  pr_auc_average_precision=average_precision_score(test_y, scores), brier=brier_score_loss(test_y, scores),
                  confusion_matrix=[[tn, fp], [fn, tp]], false_positive_rate=fp/(tn+fp),
                  false_negative_rate=fn/(fn+tp), batch_ms_per_pair=latency)
    joblib.dump(model, options.model)
    options.report.write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
    print(json.dumps(report, indent=2))


if __name__ == "__main__":
    main()
