import { expect, Locator, Page } from '@playwright/test';

/**
 * Beantwortet die offene Rückfrage mit dem Knopf, der die Handlung nennt (seit 1.245.x nirgends mehr „OK“, DESIGN 5.6),
 * und wartet, bis sie zu ist. Der Name ist Pflicht: so fällt auf, wenn die Rückfrage einer anderen Handlung gilt.
 */
export async function confirmWith(page: Page, action: string): Promise<void> {
  const dialog = page.locator('app-confirm-dialog');
  await dialog.getByRole('button', { name: action, exact: true }).click();
  await expect(dialog).toHaveCount(0);
}

const JUMP = {
  start: { question: 'Really jump to the very beginning?', action: 'To the start' },
  end: { question: 'Really jump to the very end?', action: 'To the end' },
} as const;

/** Klick auf „Anfang“ oder „Ende“ einer Zugleiste samt Rückfrage vor dem Sprung (1.243.4). */
export async function jumpTo(page: Page, button: Locator, where: keyof typeof JUMP): Promise<void> {
  await button.click();
  await expect(page.locator('app-confirm-dialog')).toContainText(JUMP[where].question);
  await confirmWith(page, JUMP[where].action);
}
