"""The block of an address comes from page heap's own records."""

from pathlib import Path
import sys
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from page_heap_sample import IN_USE, RELEASED, dump
from windows_page_heap import Dump, find


class RecordTests(unittest.TestCase):
    def test_an_address_leads_to_its_block_and_the_stack_of_the_last_work_on_it(self):
        memory = Dump(dump([IN_USE, RELEASED]))
        last = IN_USE["region"] + IN_USE["region_size"] - 1
        for address, expected in ((IN_USE["address"], IN_USE), (IN_USE["region"], IN_USE), (last, IN_USE),
                                  (RELEASED["address"] + 4, RELEASED), (RELEASED["record"], RELEASED)):
            with self.subTest(address=f"{address:#x}"):
                block, known = find(memory, address)
                self.assertEqual((expected["address"], expected["size"], expected is RELEASED, expected["calls"]),
                                 (block.address, block.size, block.released, block.calls))
                self.assertEqual(2, known)

    def test_a_block_keeps_its_place_when_its_stack_is_gone(self):
        block, _ = find(Dump(dump([{**IN_USE, "calls": ()}])), IN_USE["address"])
        self.assertEqual((IN_USE["address"], ()), (block.address, block.calls))

    def test_a_stack_word_that_leads_nowhere_costs_no_block(self):
        # Read from 4 bytes further, the first call holds a depth of 3, and 12 bytes follow it.
        broken = {**RELEASED, "calls": (0x7FF700031D43, 0), "stack_shift": 4}
        memory = Dump(dump([IN_USE, broken]))
        for wanted in (IN_USE, broken):
            with self.subTest(address=f"{wanted['address']:#x}"):
                self.assertEqual((wanted["address"], 2), (find(memory, wanted["address"])[0].address, find(memory, wanted["address"])[1]))

    def test_an_address_outside_every_block_has_none(self):
        memory = Dump(dump([IN_USE, RELEASED]))
        for address in (0x10, IN_USE["region"] - 1, IN_USE["region"] + IN_USE["region_size"]):
            with self.subTest(address=f"{address:#x}"):
                self.assertEqual((None, 2), find(memory, address))

    def test_a_record_that_does_not_fit_together_is_no_block(self):
        for change in ({"region": IN_USE["region"] + 8}, {"region_size": 0x2008}, {"region_size": 0}, {"flags": 0x1020},
                       {"flags": 0x10}, {"address": IN_USE["region"] - 16}, {"size": 0x3000}):
            with self.subTest(change=change):
                self.assertEqual((None, 0), find(Dump(dump([{**IN_USE, **change}])), IN_USE["address"]))

    def test_a_file_that_is_no_dump_is_refused(self):
        with self.assertRaises(ValueError):
            Dump(b"MZ" + bytes(64))


if __name__ == "__main__":
    unittest.main()
