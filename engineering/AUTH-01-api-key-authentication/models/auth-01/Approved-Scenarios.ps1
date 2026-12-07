# The endpoint and credential IDs from the approved AUTH-01 decision table.
# Expected HTTP status and effects are evaluated by TLC.
foreach ($endpoint in 'create-product', 'get-product') {
    foreach ($credential in 'comma-joined', 'duplicate', 'empty', 'malformed', 'missing', 'unrecognized', 'valid', 'whitespace') {
        "AUTH-01/$endpoint/$credential"
    }
}
