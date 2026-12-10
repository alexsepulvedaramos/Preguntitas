import { Component, computed, inject, input, model } from '@angular/core';

import { HlmButtonImports } from '@spartan-ng/helm/button';
import { HlmDatePickerImports } from '@spartan-ng/helm/date-picker';

import {
  FLASH_ANONYMOUS_AUTHOR_PRICE,
  FLASH_ANONYMOUS_VOTES_PRICE,
  FLASH_CAPSULE_MAX_DAYS,
  FLASH_CAPSULE_MIN_DAYS,
  FLASH_CAPSULE_PRICE,
} from '../../../../core/models/coin.model';
import { I18nService } from '../../../../core/i18n/i18n.service';
import { TranslationKey } from '../../../../core/i18n/translation.types';
import { provideCalendarI18n } from '../../../../core/i18n/calendar-i18n';
import { GlyphComponent } from '../../../../shared/components/glyph/glyph.component';
import { GlyphName } from '../../../../shared/components/glyph/glyphs';
import { CoinTextComponent } from '../../../../shared/components/coin/coin-text.component';

// A local calendar day as the API wants it (YYYY-MM-DD).
export function toLocalDateString(date: Date): string {
  const pad = (n: number) => String(n).padStart(2, '0');
  return `${date.getFullYear()}-${pad(date.getMonth() + 1)}-${pad(date.getDate())}`;
}

function addDays(days: number): Date {
  const d = new Date();
  d.setHours(12, 0, 0, 0);
  d.setDate(d.getDate() + days);
  return d;
}

function addMonths(months: number): Date {
  const d = new Date();
  d.setHours(12, 0, 0, 0);
  d.setMonth(d.getMonth() + months);
  return d;
}

// Whole days from today to a local YYYY-MM-DD.
export function daysFromToday(value: string): number {
  const [y, m, d] = value.split('-').map(Number);
  return Math.round((new Date(y, m - 1, d, 12).getTime() - addDays(0).getTime()) / 86_400_000);
}

function capsuleYears(min: Date, max: Date): number[] {
  const years: number[] = [];
  for (let y = min.getFullYear(); y <= max.getFullYear(); y++) years.push(y);
  return years;
}

// The extras of any new question (1.36.0, §17.19): anonymous author, anonymous votes and time
// capsule, combinable, each a tile with its price. The capsule opens on any day from tomorrow to
// a year ahead: three shortcuts plus a date picker. On a flash that day is the date; on a daily
// or pool question it's a delay counted from the day it comes out (`relative`).
@Component({
  selector: 'app-question-extras',
  host: { class: 'flex min-w-0 flex-col gap-3' },
  imports: [HlmButtonImports, HlmDatePickerImports, GlyphComponent, CoinTextComponent],
  providers: [provideCalendarI18n(() => capsuleYears(addDays(FLASH_CAPSULE_MIN_DAYS), addDays(FLASH_CAPSULE_MAX_DAYS)))],
  template: `
    <div class="grid grid-cols-3 gap-2">
      @for (extra of extras; track extra.glyph) {
        <button
          type="button"
          class="flex min-h-28 flex-col items-center justify-center gap-1.5 rounded-default border-2 px-1.5 py-2.5 text-center transition-colors focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring"
          [class]="isOn(extra.glyph) ? 'border-accent bg-accent/15' : 'border-border bg-card hover:bg-muted'"
          [attr.aria-pressed]="isOn(extra.glyph)"
          (click)="set(extra.glyph, !isOn(extra.glyph))"
        >
          <app-glyph [name]="extra.glyph" size="sm" />
          <span class="text-xs font-semibold leading-tight text-foreground">{{ t(extra.title) }}</span>
          <app-coin-text class="text-xs font-semibold text-foreground" [text]="t('coins.amount', { coins: extra.price })" />
        </button>
      }
    </div>

    @if (capsuleOpensOn() !== null) {
      <div class="grid grid-cols-4 gap-2">
        @for (shortcut of shortcuts; track shortcut.label) {
          <button
            type="button"
            hlmBtn
            variant="outline"
            size="sm"
            class="w-full rounded-full px-2 transition-colors focus-visible:ring-2 focus-visible:ring-ring"
            [class]="capsuleOpensOn() === shortcut.date ? 'border-accent bg-accent/15' : ''"
            [attr.aria-pressed]="capsuleOpensOn() === shortcut.date"
            (click)="capsuleOpensOn.set(shortcut.date)"
          >
            {{ t(shortcut.label) }}
          </button>
        }
        <hlm-date-picker
          [date]="pickerDate()"
          [autoCloseOnSelect]="true"
          [min]="minDate"
          [max]="maxDate"
          [formatDate]="formatChip"
          captionLayout="dropdown"
          align="end"
          (dateChange)="onPick($event)"
        >
          <hlm-date-picker-trigger
            class="h-8 w-full justify-center gap-1 rounded-full px-2 font-normal transition-colors"
            [class]="isCustomDate() ? 'border-accent bg-accent/15' : ''"
            variant="outline"
            [showTrigger]="false"
          >
            {{ t('flash.capsuleOther') }}
          </hlm-date-picker-trigger>
        </hlm-date-picker>
      </div>
      <p class="text-xs text-muted-foreground" aria-live="polite">{{ openingLabel() }}</p>
    }
  `,
})
export class QuestionExtrasComponent {
  private readonly i18n = inject(I18nService);
  protected readonly t = this.i18n.t;

  public readonly anonymousAuthor = model(false);
  public readonly anonymousVotes = model(false);
  // Local YYYY-MM-DD the capsule opens on; null = no capsule.
  public readonly capsuleOpensOn = model<string | null>(null);
  // A daily or pool question: the capsule is counted from the day it comes out.
  public readonly relative = input(false);

  protected readonly extras: { glyph: GlyphName; title: TranslationKey; price: number }[] = [
    { glyph: 'anonymous', title: 'flash.anonymousAuthorLabel', price: FLASH_ANONYMOUS_AUTHOR_PRICE },
    { glyph: 'secretVotes', title: 'flash.anonymousVotesLabel', price: FLASH_ANONYMOUS_VOTES_PRICE },
    { glyph: 'capsule', title: 'flash.capsuleLabel', price: FLASH_CAPSULE_PRICE },
  ];

  protected readonly minDate = addDays(FLASH_CAPSULE_MIN_DAYS);
  protected readonly maxDate = addDays(FLASH_CAPSULE_MAX_DAYS);

  protected readonly shortcuts: { label: TranslationKey; date: string }[] = [
    { label: 'flash.capsuleOneMonth', date: toLocalDateString(addMonths(1)) },
    { label: 'flash.capsuleSixMonths', date: toLocalDateString(addMonths(6)) },
    { label: 'flash.capsuleOneYear', date: toLocalDateString(addDays(FLASH_CAPSULE_MAX_DAYS)) },
  ];

  // The «Otra» chip shows a picked day itself («22 nov»), but not one a shortcut already marks.
  protected readonly isCustomDate = computed(() => {
    const value = this.capsuleOpensOn();
    return !!value && !this.shortcuts.some((s) => s.date === value);
  });
  protected readonly formatChip = (date: Date) =>
    this.shortcuts.some((s) => s.date === toLocalDateString(date))
      ? this.t('flash.capsuleOther')
      : this.i18n.formatDate(date, { day: 'numeric', month: 'short' });

  protected readonly pickerDate = computed(() => {
    const value = this.capsuleOpensOn();
    if (!value) return undefined;
    const [y, m, d] = value.split('-').map(Number);
    return new Date(y, m - 1, d, 12);
  });

  protected readonly openingLabel = computed(() => {
    const value = this.capsuleOpensOn();
    const date = this.pickerDate();
    if (!value || !date) return '';
    return this.relative()
      ? this.t('createQuestion.capsuleAfter', { count: daysFromToday(value) })
      : this.t('flash.capsuleOpensOn', {
          date: this.i18n.formatDate(date, { day: 'numeric', month: 'short', year: 'numeric' }),
        });
  });

  isOn(extra: GlyphName): boolean {
    if (extra === 'anonymous') return this.anonymousAuthor();
    if (extra === 'secretVotes') return this.anonymousVotes();
    return this.capsuleOpensOn() !== null;
  }

  set(extra: GlyphName, on: boolean) {
    if (extra === 'anonymous') this.anonymousAuthor.set(on);
    else if (extra === 'secretVotes') this.anonymousVotes.set(on);
    else this.capsuleOpensOn.set(on ? this.shortcuts[0].date : null);
  }

  onPick(date: Date | undefined) {
    if (date) this.capsuleOpensOn.set(toLocalDateString(date));
  }
}
