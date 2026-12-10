import { Component, input, model } from '@angular/core';

import { HlmSwitchImports } from '@spartan-ng/helm/switch';

// One «Ajustes» row of the create-question form (1.36.0): the setting's name and its switch.
@Component({
  selector: 'app-setting-switch',
  host: { class: 'block border-b border-border last:border-b-0' },
  imports: [HlmSwitchImports],
  template: `
    <label class="flex min-h-12 cursor-pointer items-center gap-3 py-1.5 select-none">
      <span class="min-w-0 flex-1 text-sm font-semibold text-foreground">{{ label() }}</span>
      <hlm-switch [checked]="value()" (checkedChange)="value.set($event)" [aria-label]="label()" />
    </label>
  `,
})
export class SettingSwitchComponent {
  public readonly label = input.required<string>();
  public readonly value = model(false);
}
