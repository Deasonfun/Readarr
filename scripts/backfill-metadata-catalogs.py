#!/usr/bin/env python3
"""Backfill cached author/work links, without fetching books or changing Readarr.

Requires psycopg[binary] and orjson. Default is read-only (temporary SQL index
only). --apply requires a private backup directory; author rows are backed up
before updates. Concurrently changed authors are skipped, never overwritten.
"""
import argparse
import base64
import datetime
import gzip
import hashlib
import itertools
import json
import os
from pathlib import Path
import time
from typing import Any

import orjson  # pyright: ignore[reportMissingImports]
import psycopg


def primary_author(work):
    if not isinstance(work, dict) or not isinstance(work.get('ForeignId'), int):
        return None
    editions = [b for b in work.get('Books') or [] if b and b.get('Contributors')]
    if not editions:
        return None
    best = max(editions, key=lambda b: (b.get('RatingCount') or 0) * (b.get('AverageRating') or 0))
    author_id = best['Contributors'][0].get('ForeignId')
    if not any(a.get('ForeignId') == author_id for a in work.get('Authors') or []):
        return None
    return author_id


def merge_author(author, incoming):
    works = {w['ForeignId']: w for w in author.get('Works') or []}
    added = set(incoming) - set(works)
    if not added:
        return None
    works.update(incoming)
    result = dict(author)
    result['Works'] = sorted(works.values(), key=lambda w: w['ForeignId'])
    count = 0
    total = 0
    for work in result['Works']:
        resources = [work] if work.get('RatingCount') else work.get('Books') or []
        for resource in resources:
            votes = resource.get('RatingCount') or 0
            count += votes
            total += resource.get('RatingSum') or votes * (resource.get('AverageRating') or 0)
    result['RatingCount'] = count
    result['AverageRating'] = total / count if count else 0
    return result


def digest(data):
    return hashlib.sha256(data).hexdigest()


def private_open(path, mode='w'):
    fd = os.open(path, os.O_CREAT | os.O_WRONLY | os.O_TRUNC, 0o600)
    return os.fdopen(fd, mode)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--host', required=True)
    parser.add_argument('--dbname', default='readarr_metadata')
    parser.add_argument('--user', default='readarr_metadata')
    parser.add_argument('--password-file', default='.bundle/metadata-db-password')
    parser.add_argument('--apply', action='store_true')
    parser.add_argument('--backup-dir', type=Path)
    args = parser.parse_args()
    if args.apply and args.backup_dir is None:
        parser.error('--apply requires --backup-dir')
    backup = args.backup_dir
    if backup:
        backup.mkdir(mode=0o700, parents=True, exist_ok=False)
    options = dict(host=args.host, dbname=args.dbname, user=args.user,
                   password=Path(args.password_file).read_text().strip(), connect_timeout=10)
    started = time.monotonic()
    originals = {}
    stats: dict[str, Any] = dict(authors=0, workRecords=0, indexedWorks=0, updatedAuthors=0,
                 unchangedAuthors=0, concurrentSkips=0, addedLinks=0, apply=args.apply)
    archive_file = private_open(backup / 'author-rows.jsonl.gz', 'wb') if backup else None
    archive = gzip.GzipFile(fileobj=archive_file, mode='wb', compresslevel=1) if archive_file else None
    try:
        with psycopg.connect(**options) as reader:
            with reader.cursor(name='author_backup') as cursor:
                cursor.itersize = 128
                cursor.execute("SELECT key,value,expires FROM cache WHERE key ~ '^a[0-9]+$'")
                for key, value, expires in cursor:
                    raw = bytes(value)
                    if archive:
                        row = dict(key=key, value=base64.b64encode(raw).decode(), expires=expires.isoformat())
                        archive.write(orjson.dumps(row) + b'\n')
                    try:
                        author = orjson.loads(gzip.decompress(raw))
                    except (ValueError, OSError):
                        continue
                    if not isinstance(author, dict) or not isinstance(author.get('ForeignId'), int):
                        continue
                    author_id = author['ForeignId']
                    if key != 'a' + str(author_id):
                        continue
                    originals[author_id] = digest(raw)
                    stats['authors'] += 1
    finally:
        if archive:
            archive.close()
            assert archive_file is not None
            archive_file.flush()
            os.fsync(archive_file.fileno())
            archive_file.close()
    label = 'Author backup complete: ' if backup else 'Author records inspected: '
    print(label + str(stats['authors']), flush=True)

    # A temporary index contains only keys, not another copy of the large cache.
    # It is automatically removed when this connection closes.
    with psycopg.connect(**options) as index, psycopg.connect(**options) as reader:
        index.execute('CREATE TEMP TABLE author_work_recovery (author_id bigint, work_key text)')
        with index.cursor().copy('COPY author_work_recovery FROM STDIN') as target:
            with reader.cursor(name='work_scan') as cursor:
                cursor.itersize = 128
                cursor.execute("SELECT key,value FROM cache WHERE key ~ '^w[0-9]+$'")
                for key, value in cursor:
                    stats['workRecords'] += 1
                    try:
                        work = orjson.loads(gzip.decompress(bytes(value)))
                    except (ValueError, OSError):
                        continue
                    author_id = primary_author(work)
                    if author_id not in originals or key != 'w' + str(work['ForeignId']):
                        continue
                    target.write_row((author_id, key))
                    stats['indexedWorks'] += 1
        index.execute('CREATE INDEX ON author_work_recovery(author_id)')
        index.commit()
        print('Indexed cached works: ' + str(stats['indexedWorks']), flush=True)
        log = private_open(backup / 'changes.jsonl') if backup else None
        try:
            with psycopg.connect(**options, autocommit=True) as writer:
                with index.cursor(name='work_groups') as cursor:
                    cursor.itersize = 128
                    cursor.execute('SELECT i.author_id,w.value FROM author_work_recovery i JOIN cache w ON w.key=i.work_key ORDER BY i.author_id')
                    for author_id, group in itertools.groupby(cursor, key=lambda row: row[0]):
                        incoming = {}
                        for _, value in group:
                            work = orjson.loads(gzip.decompress(bytes(value)))
                            incoming[work['ForeignId']] = work
                        row = writer.execute('SELECT value FROM cache WHERE key=%s', ('a' + str(author_id),)).fetchone()
                        if row is None or digest(bytes(row[0])) != originals[author_id]:
                            stats['concurrentSkips'] += 1
                            continue
                        previous = bytes(row[0])
                        author = orjson.loads(gzip.decompress(previous))
                        merged = merge_author(author, incoming)
                        if merged is None:
                            stats['unchangedAuthors'] += 1
                            continue
                        new = gzip.compress(orjson.dumps(merged), compresslevel=1)
                        key = 'a' + str(author_id)
                        if args.apply:
                            result = writer.execute('UPDATE cache SET value=%s WHERE key=%s AND value=%s', (new, key, previous))
                            if result.rowcount != 1:
                                stats['concurrentSkips'] += 1
                                continue
                        stats['updatedAuthors'] += 1
                        added = len(merged['Works']) - len(author.get('Works') or [])
                        stats['addedLinks'] += added
                        if log:
                            log.write(json.dumps(dict(key=key, before_sha256=digest(previous),
                                                      after_sha256=digest(new), beforeWorks=len(author.get('Works') or []),
                                                      afterWorks=len(merged['Works']), applied=args.apply)) + '\n')
                            log.flush()
        finally:
            if log:
                os.fsync(log.fileno())
                log.close()
    stats['seconds'] = round(time.monotonic() - started, 2)
    stats['completedAt'] = datetime.datetime.now(datetime.timezone.utc).isoformat()
    if backup:
        with private_open(backup / 'summary.json') as out:
            json.dump(stats, out, indent=2)
    print(json.dumps(stats), flush=True)


if __name__ == '__main__':
    main()
