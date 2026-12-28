import type {
  CreateRemoteSecretRequest,
  ImportRemoteSecretRequest,
  SecretOwner,
  RotateSecretRequest,
  RotateTenantKeyRequest,
} from '@ncodegroup/identity-api';
import {
  useCreateRemoteSecretMutation,
  useCreateSecretMutation,
  useDeleteSecretMutation,
  useImportRemoteSecretMutation,
  useLazyGetSecretPublicKeyQuery,
  useListSecretsQuery,
  useRotateSecretMutation,
  useRotateTenantKeyMutation,
} from '@ncodegroup/identity-store';
import { useTenantCell } from '../tenantCell.js';
import { SecretsManager } from './SecretsManager.js';

export type OwnerSecretsTabProps = {
  readonly owner: SecretOwner;
  /** The owner noun used in headings and empty/warning copy (e.g. "client", "tenant", "resource server"). */
  readonly ownerLabel: string;
};

/**
 * Container: the secrets of any secret owner (a tenant, or a client or resource server in a scope; ADR-1257). The
 * platform and a team hold settings only, wiring the owner-generic secret endpoints to the shared
 * {@link SecretsManager}. Secrets honor the one-time reveal (ADR-1050). The rotate action rotates a client's shared
 * secret and hands a tenant's key over to a successor (ADR-1556); creating and binding a KMS-held key is offered only
 * for a tenant owner, and the opt-in to roll over as itself for a tenant or resource server owner.
 */
export function OwnerSecretsTab({ owner, ownerLabel }: OwnerSecretsTabProps) {
  const cell = useTenantCell();
  const { data, isLoading, error } = useListSecretsQuery({ ...owner, cell });
  const [createSecret, { isLoading: isCreating }] = useCreateSecretMutation();
  const [deleteSecret, { isLoading: isDeleting }] = useDeleteSecretMutation();
  const [rotateSecret, { isLoading: isRotating }] = useRotateSecretMutation();
  const [createRemoteSecret, { isLoading: isCreatingRemote }] = useCreateRemoteSecretMutation();
  const [rotateTenantKey, { isLoading: isRotatingKey }] = useRotateTenantKeyMutation();
  const [importRemoteSecret, { isLoading: isBinding }] = useImportRemoteSecretMutation();
  const [getPublicKey] = useLazyGetSecretPublicKeyQuery();
  // Only a client's shared secrets rotate in one call.
  const clientOwner = owner.kind === 'client' ? owner : undefined;
  // Only a tenant's keys are held in a key management service.
  const tenantOwner = owner.kind === 'tenant' ? owner : undefined;

  return (
    <SecretsManager
      ownerLabel={ownerLabel}
      secrets={data?.secrets ?? []}
      isLoading={isLoading}
      loadError={Boolean(error)}
      isCreating={isCreating || isCreatingRemote}
      isDeleting={isDeleting}
      onCreate={(body) => createSecret({ owner, body, cell }).unwrap()}
      onDelete={(secretId) => deleteSecret({ owner, secretId, cell }).unwrap()}
      onExportPublicKey={(secretId) => getPublicKey({ owner, secretId, cell }).unwrap()}
      offersAutomaticRollover={owner.kind === 'tenant' || owner.kind === 'resource-server'}
      {...(clientOwner
        ? {
            onRotate: (secretId: string, body: RotateSecretRequest) =>
              rotateSecret({ owner: clientOwner, secretId, body, cell }).unwrap(),
            isRotating,
          }
        : {})}
      {...(tenantOwner
        ? {
            onCreateRemote: (body: CreateRemoteSecretRequest) =>
              createRemoteSecret({ tenantId: tenantOwner.tenantId, body, cell }).unwrap(),
            onImportRemote: (body: ImportRemoteSecretRequest) =>
              importRemoteSecret({ tenantId: tenantOwner.tenantId, body, cell }).unwrap(),
            onRotateKey: (secretId: string, body: RotateTenantKeyRequest) =>
              rotateTenantKey({ tenantId: tenantOwner.tenantId, secretId, body, cell }).unwrap(),
            isRotating: isRotatingKey,
            isBinding,
          }
        : {})}
    />
  );
}
