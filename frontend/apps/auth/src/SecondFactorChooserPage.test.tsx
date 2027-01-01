import { describe, expect, it } from 'vitest';
import { render, screen } from '@testing-library/react';
import { AppThemeProvider } from '@ncodegroup/identity-ui';
import { SecondFactorChooserPage } from './SecondFactorChooserPage.js';
import { en } from './i18n/en.js';

describe('SecondFactorChooserPage', () => {
  it('posts the kind the end-user chooses', () => {
    const { container } = render(
      <AppThemeProvider>
        <SecondFactorChooserPage
          antiforgeryToken="tok"
          kinds={[
            { kind: 'totp', displayName: 'Authenticator app' },
            { kind: 'recovery_code', displayName: 'Recovery code' },
          ]}
        />
      </AppThemeProvider>,
    );

    expect(screen.getByRole('heading', { level: 1 })).toHaveTextContent(en.secondFactor.title);
    const form = container.querySelector('form');
    expect(form).toHaveAttribute('action', '/account/login/second-factor');
    expect(form).toHaveAttribute('method', 'post');
    expect(container.querySelector('input[name="__RequestVerificationToken"]')).toHaveValue('tok');
    expect(container.querySelector('input[name="ui_locales"]')).toBeNull();
    const buttons = screen.getAllByRole<HTMLButtonElement>('button');
    expect(buttons.map(({ name, type, value }) => [name, type, value])).toEqual([
      ['kind', 'submit', 'totp'],
      ['kind', 'submit', 'recovery_code'],
    ]);
    expect(buttons.map((button) => button.textContent)).toEqual([
      'Authenticator app',
      'Recovery code',
    ]);
  });
});
