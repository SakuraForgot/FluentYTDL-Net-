import { t } from '../i18n'

/** From here on YouTube tends to slow down or refuse requests. */
const MANY_DOWNLOADS = 4

/** A warning about running this many downloads at once, or null when it is fine. */
export const concurrencyWarning = (count: number): string | null => (count >= MANY_DOWNLOADS ? t('settings.download.concWarning') : null)
