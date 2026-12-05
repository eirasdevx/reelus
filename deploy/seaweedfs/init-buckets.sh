#!/bin/sh
# One-shot: creates the private buckets with the admin identity. Buckets are never public.
set -eu
export AWS_ACCESS_KEY_ID="$S3_ADMIN_ACCESS_KEY" AWS_SECRET_ACCESS_KEY="$S3_ADMIN_SECRET_KEY" AWS_DEFAULT_REGION=us-east-1
for b in reelus-quarantine reelus-published; do
  aws --endpoint-url http://seaweedfs:8333 s3api head-bucket --bucket "$b" 2>/dev/null \
    || aws --endpoint-url http://seaweedfs:8333 s3api create-bucket --bucket "$b"
done
echo "buckets ready"
