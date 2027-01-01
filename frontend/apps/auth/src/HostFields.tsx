import { ANTIFORGERY_FIELD, UI_LOCALES_FIELD } from './params.js';
import { useLocale } from './i18n/LocaleContext.js';

export type HostFieldsProps = {
  /** The antiforgery request token echoed from the host-set cookie. */
  readonly antiforgeryToken: string;
};

/**
 * The hidden fields every second-factor form posts: the antiforgery token, and the language the host selected for the
 * page, if any, so the page it redirects to renders in the same one.
 */
export function HostFields({ antiforgeryToken }: HostFieldsProps) {
  const { pageLanguage } = useLocale();
  return (
    <>
      <input type="hidden" name={ANTIFORGERY_FIELD} value={antiforgeryToken} />
      {pageLanguage ? <input type="hidden" name={UI_LOCALES_FIELD} value={pageLanguage} /> : null}
    </>
  );
}
