import importlib.util
from pathlib import Path
import unittest

spec = importlib.util.spec_from_file_location('compat', Path(__file__).with_name('sync-public-api-token.py'))
assert spec is not None and spec.loader is not None
compat = importlib.util.module_from_spec(spec)
spec.loader.exec_module(compat)


class PublicTokenCompatibilityTests(unittest.TestCase):
    def setUp(self):
        self.old = (b'da2-' + b'a' * 22).hex()
        self.current = (b'da2-' + b'b' * 22).hex()
        self.source = 'defaultToken, err := hex.DecodeString("' + self.old + '")\n'

    def test_preserves_token_from_pinned_binary_without_changing_other_code(self):
        result = compat.synchronize(b'prefix:' + self.current.encode() + b':suffix', self.source)
        self.assertEqual(result, self.source.replace(self.old, self.current))

    def test_missing_token_is_rejected(self):
        with self.assertRaises(ValueError):
            compat.synchronize(b'no token here', self.source)

    def test_ambiguous_tokens_are_rejected(self):
        with self.assertRaises(ValueError):
            compat.synchronize(self.old.encode() + b':' + self.current.encode(), self.source)

    def test_unexpected_source_is_rejected(self):
        with self.assertRaises(ValueError):
            compat.synchronize(self.current.encode(), 'unrelated code')


if __name__ == '__main__':
    unittest.main()
