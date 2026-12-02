# Update Product architecture

The Products endpoint group applies the existing API key policy before request binding. PUT targets the route ID and accepts only Name and Price as mutable fields. It validates the same bounds and trims names as POST. PUT also rejects NUL, which PostgreSQL text cannot store. Existing POST behavior is preserved.

GET reads the response fields and version in one query and emits an opaque strong ETag scoped to the product and representation. Its existing JSON body stays the same. Add a non-null bigint version with a database default of 1 so existing rows and new rows created by older writers have a valid initial version.

After binding and validation, PUT looks up the product. A missing row returns 404. For an existing row, an absent If-Match returns 428 and a malformed value or wildcard returns 400. A valid list must contain a case-sensitive strong match for the current ETag. Weak or foreign tags alone and stale tags return 412.

A single SQL UPDATE matches both the route ID and the version observed above. It replaces only Name and Price and increments the version, including for identical payloads. PostgreSQL rechecks the predicate after waiting for a competing writer. One affected row returns 204 and zero returns 412. A successful response carries no ETag because the submitted representation may be normalized. The client can retrieve the current ETag via GET. Database errors leave the row unchanged. A lost response after commit can be resolved with GET.

Test competing writers using a PostgreSQL test trigger and an advisory lock. Hold the first writer until the second waits on the row, then release the first writer and verify the outcome and durable state. Model credential admission abstractly and use the existing AUTH model for the detailed authentication contract. Model the precondition, concurrent writers, and atomic replacement explicitly. HTTP parsing, provider behavior and the migration require direct checks.
