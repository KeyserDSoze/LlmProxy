## 2026-11-30 — Capacity announced answer length; production 0.2.87

- Capacity dialog: `Largest answer announced to clients` dropdown (`publishedOutputChoices`, bounded by the announced window, “Not declared” allowed); saved alone with `PUT /api/admin/models/{id}/properties` (no restart) or together with a context change. Vitest 143, Playwright capacity 9/9, visual capacity baselines updated, Admin build.
- Production: DB backup, direct SQL update of `muse-glimmer-30b` max output (8192 → 32768, guarded by current values) with a manual audit row, then `llmproxyctl update 0.2.87` (the gateway publishes models from PostgreSQL at start; a direct SQL change is not propagated by Redis reconcile). `/v1/models/details` shows 32768. No admin API call was possible from the host (Entra only), so the Agent update remains an owner action in Admin.

