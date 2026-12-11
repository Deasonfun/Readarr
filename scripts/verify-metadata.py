#!/usr/bin/env python3
"""Exercise real metadata search/hydration and optionally Readarr's Add New API.

Read-only with respect to the Readarr library: no authors/books are added.
"""
import argparse
import json
from urllib.error import HTTPError, URLError
from urllib.parse import urlencode, urlsplit
from urllib.request import HTTPRedirectHandler, Request, build_opener
import xml.etree.ElementTree as ET


class SameOriginRedirect(HTTPRedirectHandler):
    def redirect_request(self, req, fp, code, msg, headers, newurl):
        old, new = urlsplit(req.full_url), urlsplit(newurl)
        if (old.scheme, old.netloc) != (new.scheme, new.netloc):
            raise RuntimeError("Refusing cross-origin redirect during verification")
        return super().redirect_request(req, fp, code, msg, headers, newurl)


def fetch(url, data=None, api_key=None):
    headers = {"Accept": "application/json"}
    if api_key:
        headers["X-Api-Key"] = api_key
    if data is not None:
        headers["Content-Type"] = "application/json"
    request = Request(url, data=json.dumps(data).encode() if data is not None else None, headers=headers)
    with build_opener(SameOriginRedirect()).open(request, timeout=150) as response:
        return json.load(response)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--metadata-url", default="http://127.0.0.1:8788")
    parser.add_argument("--query", default="camus")
    parser.add_argument("--readarr-url", default="http://127.0.0.1:8787")
    parser.add_argument("--readarr-config", help="Local config.xml containing the API key; never printed")
    args = parser.parse_args()
    metadata = args.metadata_url.rstrip("/")
    hits = fetch(metadata + "/search?" + urlencode({"q": args.query}))
    if not isinstance(hits, list):
        raise RuntimeError("Metadata search returned the wrong JSON shape")
    ids = list(dict.fromkeys(hit["bookId"] for hit in hits if isinstance(hit, dict) and hit.get("bookId")))[:5]
    if not ids:
        raise RuntimeError("Metadata search returned no book IDs for the requested query")
    hydrated = fetch(metadata + "/book/bulk", ids)
    works, authors = hydrated.get("Works", []), hydrated.get("Authors", [])
    if not works or not authors:
        raise RuntimeError("Metadata hydration did not return both works and authors")
    print("Metadata search and hydration: PASS")
    print("Authors:", "; ".join(str(a.get("Name", "")) for a in authors))
    print("Books:", "; ".join(str(w.get("Title", "")) for w in works))
    if args.readarr_config:
        api_key = ET.parse(args.readarr_config).getroot().findtext("ApiKey")
        if not api_key:
            raise RuntimeError("Readarr config has no API key")
        results = fetch(args.readarr_url.rstrip("/") + "/api/v1/search?" + urlencode({"term": args.query}), api_key=api_key)
        if not isinstance(results, list) or not any(r.get("book") for r in results):
            raise RuntimeError("Readarr Add New search did not return usable books")
        print("Readarr Add New search: PASS (" + str(len(results)) + " results)")
    print("No library entries were created or modified by this verification.")


if __name__ == "__main__":
    try:
        main()
    except HTTPError as error:
        raise SystemExit("Verification failed: HTTP " + str(error.code)) from None
    except (URLError, RuntimeError, ValueError, KeyError, ET.ParseError, OSError) as error:
        raise SystemExit("Verification failed: " + str(error)) from None
