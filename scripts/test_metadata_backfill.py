import copy
import importlib.util
from pathlib import Path
import unittest

spec = importlib.util.spec_from_file_location('backfill', Path(__file__).with_name('backfill-metadata-catalogs.py'))
assert spec is not None and spec.loader is not None
backfill = importlib.util.module_from_spec(spec)
spec.loader.exec_module(backfill)


class CatalogBackfillTests(unittest.TestCase):
    def test_primary_author_matches_most_popular_edition_with_contributors(self):
        work = {'ForeignId': 12, 'Authors': [{'ForeignId': 2}, {'ForeignId': 3}], 'Books': [
            {'RatingCount': 10000, 'AverageRating': 5, 'Contributors': []},
            {'RatingCount': 1, 'AverageRating': 4, 'Contributors': [{'ForeignId': 2}]},
            {'RatingCount': 20, 'AverageRating': 4, 'Contributors': [{'ForeignId': 3}]}
        ]}
        self.assertEqual(backfill.primary_author(work), 3)

    def test_unattributed_or_empty_works_are_not_adopted(self):
        self.assertIsNone(backfill.primary_author(None))
        self.assertIsNone(backfill.primary_author({'ForeignId': 12, 'Books': []}))
        self.assertIsNone(backfill.primary_author({'ForeignId': 12, 'Authors': [], 'Books': [
            {'Contributors': [{'ForeignId': 3}]}]}))

    def test_merge_preserves_existing_works_and_author_details(self):
        old = {'ForeignId': 2, 'Name': 'Existing author', 'Description': 'Preserve this',
               'Works': [{'ForeignId': 5, 'Books': []}]}
        original = copy.deepcopy(old)
        incoming = {6: {'ForeignId': 6, 'Books': [
            {'RatingCount': 20, 'AverageRating': 4, 'RatingSum': 80}]}}
        result = backfill.merge_author(old, incoming)
        self.assertEqual([w['ForeignId'] for w in result['Works']], [5, 6])
        self.assertEqual(result['Description'], old['Description'])
        self.assertEqual(result['Name'], old['Name'])
        self.assertEqual(result['RatingCount'], 20)
        self.assertEqual(result['AverageRating'], 4)
        self.assertEqual(old, original)

    def test_repeated_merge_is_noop(self):
        work = {'ForeignId': 5, 'Books': []}
        self.assertIsNone(backfill.merge_author({'Works': [work]}, {5: work}))


if __name__ == '__main__':
    unittest.main()
