# PREVIEW-01 — Container verification

## PREVIEW-01-FEATURE

When Main CI verifies a pull request or a merge to `main`, the system shall run the candidate API and PostgreSQL in GitHub Actions containers, verify the applied migration history and exact API revision, and exercise authorized and anonymous access with run-owned synthetic fixtures.

## PREVIEW-01-MIGRATION

When a candidate changes migrations, Main CI shall apply the candidate SQL to an empty PostgreSQL database and upgrade a separate database built using the exact base SQL. The candidate API shall verify the upgraded migration history before accepting requests.

## PREVIEW-01-DELIVERY

When a pull request changes the delivery path, Main CI shall verify it with local checks and run-owned containers. Only the live release workflow shall deploy to Azure, after successful Main CI for the exact merged commit on `main`.

## PREVIEW-01-TEST-DATA

When the PostgreSQL integration reset runs, it shall remove only the allowed test rows. Migration history, protected reference data and other databases shall retain their existing data.
