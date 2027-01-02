"""Say in the verdict where the objects of a native build came from."""

from .object_store_check import HIT, MISS
from .receipts import read_json, write_json

PLAIN = "object store: compiled plain after"


class ObjectTally:
    """Counts over all parts of a run, since a build can give its slot back and go on in the next one."""

    def __init__(self, run, store, why):
        self.record = run / "objects.json"
        self.store, self.why = store, why

    def add(self, log, start):
        if not self.store:
            return
        with open(log, "rb") as output:
            output.seek(start)
            said = output.read().decode("utf-8", "replace")
        counts = read_json(self.record) or {}
        write_json(self.record, {text: counts.get(text, 0) + said.count(text) for text in (HIT, MISS, PLAIN)})

    def data(self):
        if not self.store:
            return {"objects": f"built plain, because {self.why}"} if self.why else {}
        counts = read_json(self.record) or {}
        taken, made, plain = (counts.get(text, 0) for text in (HIT, MISS, PLAIN))
        failed = f", {plain} compiled plain because the store failed for them" if plain else ""
        crowded = f", {self.why}" if self.why else ""
        return {"objects": f"{taken} of {taken + made + plain} compiles from the object store{crowded}{failed}"}
