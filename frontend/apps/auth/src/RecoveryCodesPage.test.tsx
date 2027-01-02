import { describe, expect, it } from 'vitest';
import { render, screen } from '@testing-library/react';
import { AppThemeProvider } from '@ncodegroup/identity-ui';
import { RecoveryCodesPage } from './RecoveryCodesPage.js';
import { LocaleProvider } from './i18n/LocaleContext.js';
import { en } from './i18n/en.js';

describe('RecoveryCodesPage', () => {
  it('lists each code', () => {
    const { container } = render(
      <LocaleProvider pageLanguage="en">
        <AppThemeProvider>
          <RecoveryCodesPage kindName="Recovery codes" codes={['aaaa-1111', 'bbbb-2222']} />
        </AppThemeProvider>
      </LocaleProvider>,
    );

    expect(screen.getByRole('heading', { level: 1 })).toHaveTextContent('Recovery codes');
    expect(screen.getByText(en.security.recoveryCodesPrompt)).toBeInTheDocument();
    const codes = Array.from(container.querySelectorAll('#recovery-codes code')).map(
      (code) => code.textContent,
    );
    expect(codes).toEqual(['aaaa-1111', 'bbbb-2222']);
    expect(screen.getByRole('link', { name: en.security.title })).toHaveAttribute(
      'href',
      '/account/security',
    );
  });
});
