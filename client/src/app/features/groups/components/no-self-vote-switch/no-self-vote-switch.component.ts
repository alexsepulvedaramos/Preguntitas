import { Component, inject, model } from '@angular/core';

import { HlmSwitchImports } from '@spartan-ng/helm/switch';

import { I18nService } from '../../../../core/i18n/i18n.service';

// "Nadie puede votarse a sí mismo" (§4.6): the creator's switch on questions whose answers are
// people (Superlative, Secret Pairing, Deathmatch), in their «Más opciones».
@Component({
  selector: 'app-no-self-vote-switch',
  host: { class: 'block' },
  imports: [HlmSwitchImports],
  template: `
    <label class="flex cursor-pointer items-start gap-3 select-none">
      <span class="flex min-w-0 flex-1 flex-col gap-0.5">
        <span class="text-sm font-semibold text-foreground">{{ t('createQuestion.noSelfVote') }}</span>
        <span class="text-xs text-muted-foreground">{{ t('createQuestion.noSelfVoteHint') }}</span>
      </span>
      <hlm-switch [checked]="value()" (checkedChange)="value.set($event)" [aria-label]="t('createQuestion.noSelfVote')" />
    </label>
  `,
})
export class NoSelfVoteSwitchComponent {
  protected readonly t = inject(I18nService).t;
  public readonly value = model(false);
}
