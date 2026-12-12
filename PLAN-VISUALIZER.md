# Plan visualizer

Paste Curio query-plan JSON to explore its operators and ordered inputs. Everything stays in this browser tab: nothing is uploaded, saved, or executed.

CURIOPLANVISUALIZER

## Get a plan

```sh
mise cli ./data/my-db sql execute "SELECT id, name FROM people ORDER BY name LIMIT 10" --explain
```

Paste the complete CLI JSON, a bare `plan` object, or the full response from the [SQL playground](SQL-PLAYGROUND.md)'s Explain API. Each operator has `kind`, `description`, and an `inputs` array (empty for leaves). Branches use native keyboard-accessible disclosures; Expand all / Collapse all operate on the whole tree.

These are bound operator plans, not cost estimates or execution timings. The visualizer does not validate database names, optimize SQL, or support other databases' plan formats. See [Relational queries](QUERIES.md) for execution behavior.

Input is limited to 262,144 UTF-16 code units, 512 operators, 64 levels, and 4,096 characters per operator label/description. Invalid input clears the previous tree rather than leaving a stale plan visible. Editing also clears the previous result. Reloading discards pasted content.
