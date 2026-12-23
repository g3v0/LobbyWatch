"""Optional local display for approved runners. This module never launches a job."""
from datetime import datetime
import json
import os
import sys
import tempfile
from pathlib import Path

STAGES = (
    'build', 'offline',
    'packaging',
    'ui', 'captures',
)


class Progress:
    def __init__(self, steps):
        self.stage = os.environ.get('LOBBYWATCH_PROGRESS_STAGE')
        self.rows = [{'name': name, 'state': 'Pending'} for name in steps]
        if self.stage == 'captures':
            self.rows.append(dict(name='Review HUD, Matches, Players and post-game views', state='Pending'))
        self.current = None

    def start(self, number):
        self.finish('Passed')
        self.current = number - 1
        self.rows[self.current]['state'] = 'Running'
        self.save()

    def finish(self, outcome, count=None):
        if self.current is None:
            return
        self.rows[self.current].update(state=outcome, count=count)
        self.current = None
        self.save()

    def save(self):
        if self.stage not in STAGES:
            return
        artifacts = Path(__file__).resolve().parents[1] / 'artifacts'
        root = artifacts / 'validation-progress'
        if not (root / 'index.html').is_file():
            return
        data = dict(updated=datetime.now().astimezone().isoformat(timespec='seconds'), rows=self.rows)
        # Keep the terminal and runner receipts authoritative if a browser or
        # antivirus temporarily locks the optional status page.
        try:
            with tempfile.NamedTemporaryFile(mode='w', dir=root, suffix='.tmp', encoding='utf-8',
                                             delete=False) as stream:
                stream.write('progress[' + json.dumps(self.stage) + '] = ' + json.dumps(data) + ';\n')
            Path(stream.name).replace(root / (self.stage + '.js'))
        except OSError:
            print('Could not update the optional validation page. See terminal progress.', file=sys.stderr)
