import { describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen } from '@testing-library/react';
import { LocalAccountSecondFactorList } from './LocalAccountSecondFactorList.js';

const factors = [
  {
    credentialId: 'c1',
    kind: 'email',
    name: 'Mailed code',
    createdAt: '2026-01-02T03:04:05Z',
    lastUsedAt: null,
    isSuspended: false,
  },
  {
    credentialId: 'c2',
    kind: 'totp',
    name: 'Phone',
    createdAt: '2026-01-02T03:04:05Z',
    lastUsedAt: '2026-02-03T04:05:06Z',
    isSuspended: true,
  },
];

describe('LocalAccountSecondFactorList', () => {
  it('lists the factors', () => {
    render(
      <LocalAccountSecondFactorList
        factors={factors}
        isRemoving={false}
        onRemove={vi.fn()}
        onRemoveAll={vi.fn()}
      />,
    );
    expect(screen.getByTestId('second-factor-row-c1')).toHaveTextContent('Mailed code');
    expect(screen.getByTestId('second-factor-row-c1')).toHaveTextContent('Never');
    expect(screen.getByTestId('second-factor-row-c2')).toHaveTextContent('Suspended');
    expect(screen.getByTestId('second-factor-remove-all')).toBeInTheDocument();
  });

  it('removes a factor only after confirmation', () => {
    const onRemove = vi.fn();
    render(
      <LocalAccountSecondFactorList
        factors={factors}
        isRemoving={false}
        onRemove={onRemove}
        onRemoveAll={vi.fn()}
      />,
    );
    fireEvent.click(screen.getByTestId('second-factor-remove-c2'));
    expect(onRemove).not.toHaveBeenCalled();
    expect(screen.getByText(/ends every session of the account/)).toBeInTheDocument();
    fireEvent.click(screen.getByTestId('confirm-accept'));
    expect(onRemove).toHaveBeenCalledWith('c2');
  });

  it('does not remove a factor when the confirmation is cancelled', () => {
    const onRemove = vi.fn();
    render(
      <LocalAccountSecondFactorList
        factors={factors}
        isRemoving={false}
        onRemove={onRemove}
        onRemoveAll={vi.fn()}
      />,
    );
    fireEvent.click(screen.getByTestId('second-factor-remove-c2'));
    fireEvent.click(screen.getByTestId('confirm-cancel'));
    expect(onRemove).not.toHaveBeenCalled();
  });

  it('resets all factors after confirmation', () => {
    const onRemoveAll = vi.fn();
    render(
      <LocalAccountSecondFactorList
        factors={factors}
        isRemoving={false}
        onRemove={vi.fn()}
        onRemoveAll={onRemoveAll}
      />,
    );
    fireEvent.click(screen.getByTestId('second-factor-remove-all'));
    expect(onRemoveAll).not.toHaveBeenCalled();
    fireEvent.click(screen.getByTestId('confirm-accept'));
    expect(onRemoveAll).toHaveBeenCalledTimes(1);
  });

  it('shows the empty state and a server error', () => {
    render(
      <LocalAccountSecondFactorList
        factors={[]}
        isRemoving={false}
        error="Conflict"
        onRemove={vi.fn()}
        onRemoveAll={vi.fn()}
      />,
    );
    expect(screen.getByText('No second factors.')).toBeInTheDocument();
    expect(screen.queryByTestId('second-factor-remove-all')).not.toBeInTheDocument();
    expect(screen.getByTestId('second-factors-error')).toHaveTextContent('Conflict');
  });
});
