import Button from '@mui/material/Button';
import { KIND_FIELD } from './params.js';
import type { ServerSecondFactorKind } from './secondFactorPage.js';

export type KindButtonsProps = {
  /** The kinds the host offers. */
  readonly kinds: readonly ServerSecondFactorKind[];
};

/** A submit button for each kind of second factor, which posts the kind. */
export function KindButtons({ kinds }: KindButtonsProps) {
  return (
    <>
      {kinds.map(({ kind, displayName }) => (
        <Button
          key={kind}
          name={KIND_FIELD}
          value={kind}
          type="submit"
          variant="outlined"
          fullWidth
        >
          {displayName}
        </Button>
      ))}
    </>
  );
}
