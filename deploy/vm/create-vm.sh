#!/usr/bin/env bash
set -euo pipefail

ZONE="ru-central1-a"
VM_NAME="${VM_NAME:-kaban-vm}"
SG_NAME="kabancluster-group"
YC_FOLDER_ID="b1gsvev8svt49shbce5i"

yc config set folder-id "${YC_FOLDER_ID}"

SG_ID=$(yc vpc security-group get --name "${SG_NAME}" --format json 2>/dev/null | jq -r .id) || SG_ID=$(yc vpc security-group create \
  --name "${SG_NAME}" \
  --network-name default \
  --rule "direction=ingress,port=22,protocol=tcp,v4-cidrs=[0.0.0.0/0]" \
  --rule "direction=ingress,port=80,protocol=tcp,v4-cidrs=[0.0.0.0/0]" \
  --rule "direction=egress,port=any,protocol=any,v4-cidrs=[0.0.0.0/0]" \
  --format json | jq -r .id)

yc compute instance create \
  --name "$VM_NAME" \
  --hostname "$VM_NAME" \
  --zone "$ZONE" \
  --platform standard-v3 \
  --cores 2 \
  --memory 8 \
  --core-fraction 100 \
  --preemptible \
  --create-boot-disk "name=${VM_NAME}-disk,type=network-hdd,size=20,image-folder-id=standard-images,image-family=ubuntu-2404-lts,auto-delete=yes" \
  --network-interface "subnet-name=default-${ZONE},security-group-ids=${SG_ID},nat-ip-version=ipv4" \
  --metadata-from-file user-data=cloud-init.yaml