"""Check shipped Apple and Android language resources without a device."""
from collections import Counter
from pathlib import Path
import json, re, unittest
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parents[1]
IOS = ROOT / 'clients/ios/PadScreen'
RES = ROOT / 'clients/android/app/src/main/res'


def apple_strings(path):
    # One UTF-8 key/value entry per line, with quoted escapes.
    entries = {}
    for line in path.read_text('utf-8-sig').splitlines():
        if not line.strip() or line.lstrip().startswith('//'):
            continue
        key, pos = json.JSONDecoder().raw_decode(line)
        if not line[pos:].startswith(' = ') or not line.endswith(';'):
            raise ValueError(f'Invalid strings entry in {path}')
        value = json.loads(line[pos + 3:-1])
        if key in entries:
            raise ValueError(f'{path} contains a duplicate {key}')
        entries[key] = value
    return entries


def android_strings(folder):
    return {s.get('name'): ''.join(s.itertext()) for f in folder.glob('*.xml')
            for s in ET.parse(f).findall('./string') if s.get('translatable') != 'false'}


class LanguageResources(unittest.TestCase):
    def compare(self, zh, en):
        self.assertTrue(zh and en, 'A client must ship both languages')
        self.assertSetEqual(set(zh), set(en))
        for key, value in zh.items():
            with self.subTest(key=key):
                fmt = r'%(?:\d+\$)?[-.\d]*l{0,2}[dsf@]'
                self.assertEqual(Counter(re.findall(fmt, value)), Counter(re.findall(fmt, en[key])))
                self.assertTrue(en[key].strip() or not value.strip())
                self.assertNotRegex(en[key], r'[\u4e00-\u9fff]')

    def test_ios_permission_and_interface(self):
        for file in ('Localizable.strings', 'InfoPlist.strings'):
            with self.subTest(file=file):
                paths = [IOS / (lang+'.lproj') / file for lang in ('zh-Hans','en')]
                self.assertTrue(all(p.is_file() for p in paths), 'Missing localizations for '+file)
                zh, en = map(apple_strings, paths)
                self.compare(zh, en)
                if file.startswith('Info'):
                    self.assertIn('NSLocalNetworkUsageDescription', zh)
                    self.assertIn('network', en['NSLocalNetworkUsageDescription'].lower())

    def test_android_connection_and_stream(self):
        default = android_strings(RES / 'values')
        zh = android_strings(RES / 'values-zh')
        self.compare(zh, default)
        self.assertIn('PIN', default['error_invalid_pin'])
        self.assertIn('PIN', zh['error_invalid_pin'])

if __name__ == '__main__':
    unittest.main()
