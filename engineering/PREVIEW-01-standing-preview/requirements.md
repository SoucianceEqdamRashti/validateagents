# PREVIEW-01 — Standing Azure preview

## PREVIEW-01-FEATURE

When a same-repository draft changes application behavior without changing migrations, the trusted preview workflow shall publish its tested package to the standing preview slot, verify the expected migration history and revision, and exercise authorized and anonymous access with run-owned synthetic fixtures.

## PREVIEW-01-MIGRATION

When a draft changes migrations, the trusted workflow shall start with the reviewed base schema, apply the exact candidate SQL, verify the declared upgrade outcomes, and remove the run-owned SQL helper. When an unchanged-schema draft explicitly requests rebaselining, the workflow shall require tested base and candidate SQL to be identical before restoring the verification schema.

## PREVIEW-01-DELIVERY

When a draft changes the deployment path, the workflow shall record delivery qualification independently of application preview. Evidence for one scope shall not attest to the other.

## PREVIEW-01-TEST-DATA

When the PostgreSQL integration reset runs, it shall remove only the allowed test rows. Migration history, protected reference data and other databases shall retain their existing data.
