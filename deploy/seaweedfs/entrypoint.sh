#!/bin/sh
# Writes the S3 identities file from environment variables, then starts SeaweedFS (S3 gateway on 8333).
# Two identities: an admin used only by the one-shot init job, and the API's least-privilege identity
# restricted to the two ReelUs buckets.
set -eu
umask 077
cat > /tmp/s3.json <<JSON
{
  "identities": [
    {
      "name": "admin",
      "credentials": [{ "accessKey": "${S3_ADMIN_ACCESS_KEY}", "secretKey": "${S3_ADMIN_SECRET_KEY}" }],
      "actions": ["Admin", "Read", "List", "Tagging", "Write"]
    },
    {
      "name": "reelus-app",
      "credentials": [{ "accessKey": "${REELUS_S3_ACCESS_KEY}", "secretKey": "${REELUS_S3_SECRET_KEY}" }],
      "actions": [
        "Read:reelus-quarantine", "Write:reelus-quarantine", "List:reelus-quarantine",
        "Read:reelus-published", "Write:reelus-published", "List:reelus-published"
      ]
    }
  ]
}
JSON
exec weed server -dir=/data -s3 -s3.port=8333 -s3.config=/tmp/s3.json -master.volumeSizeLimitMB=1024 -volume.max=0
