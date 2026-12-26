# Search: seventh review (26 Dec 2026) and fix plan

Done at `28d993a74`, after the new sources (officers, key points, remarks, project ideas,
industry partners) and photos: a reviewer who had not seen the earlier reviews read the code,
and about 45 searches were tried live on a copy of the development data.

**Verdict:** UX 8/10, code 8/10. Nothing High. No path shows a record the user may not open.
Show more never repeated a record; project and officer changes reached Search in about 15 s.

## Findings

| # | Finding |
|---|---|
| M1 | An applied filter that no longer matches anything has no tick box in the panel, so the next **Apply** drops it silently |
| M2 | After **Show more** and opening a result, Back shows only the first page of results |
| M3 | Did-you-mean is not offered when one or two records match, so a scanned document with the same mistake ("simulater") hides it |
| M4 | When photos cannot be searched, All shows no row and says nothing |
| L1 | "tank OR drone" finds records but no photos |
| L2 | Quotation marks are ignored |
| L3 | A click on a photo in the row on All posts an empty record type and gets a 400 |
| L4 | A search that finds only photos is logged as finding nothing and is not kept in recent searches |
| L5 | A last word that is a known short form ("tech") finds a longer word ("Technologies") only when nothing else matches |
| L6 | Show more photos can repeat or skip a photo when photos change between pages |
| L7 | With the photo library switched off, an old Photos link says search is unavailable and to try again |
| L8 | `search.md` does not mention photos |
| L9 | All remarks and notes of an idea are stored twice in its index entry |

## Plan

1. **Medium:** M1 to M4.
2. **Low:** L1 to L9.
