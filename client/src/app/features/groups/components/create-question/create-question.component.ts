import { Component, computed, effect, inject, input, output, signal } from '@angular/core';
import { NgTemplateOutlet } from '@angular/common';

import { HlmButtonImports } from '@spartan-ng/helm/button';
import { HlmFieldImports } from '@spartan-ng/helm/field';
import { HlmTextareaImports } from '@spartan-ng/helm/textarea';
import { HlmSpinnerImports } from '@spartan-ng/helm/spinner';
import { HlmAlertDialog, HlmAlertDialogImports } from '@spartan-ng/helm/alert-dialog';
import { NgIcon, provideIcons } from '@ng-icons/core';
import { lucideZap } from '@ng-icons/lucide';

import { DailyService } from '../../../../core/services/daily.service';
import { QuestionsService } from '../../../../core/services/questions.service';
import { CreateQuestion, QuestionToVote } from '../../../../core/models/question.model';
import { LaunchFlashResponse, SelectResponse } from '../../../../core/models/daily.model';
import {
  EMPTY_INVENTORY,
  FLASH_ANONYMOUS_AUTHOR_PRICE,
  FLASH_ANONYMOUS_VOTES_PRICE,
  FLASH_CAPSULE_PRICE,
  FLASH_QUESTION_PRICE,
} from '../../../../core/models/coin.model';
import { AuthService } from '../../../../core/auth/auth.service';
import { QuestionType } from '../../../../core/enums/question-type.enum';
import { QUESTION_TYPE_GLYPH, QUESTION_TYPE_LABELS } from '../../../../core/constants/question-type-labels';
import { QUESTION_TYPE_DESCRIPTIONS } from '../../../../core/constants/question-type-descriptions';
import { GroupMember } from '../../models/group.models';
import { I18nService } from '../../../../core/i18n/i18n.service';
import { TranslationKey } from '../../../../core/i18n/translation.types';
import { apiErrorMessage } from '../../../../shared/utils/api-error';

import { DeathmatchCreateComponent } from '../deathmatch-create/deathmatch-create.component';
import { ScaleCreateComponent } from '../scale-create/scale-create.component';
import { CustomPollCreateComponent } from '../custom-poll-create/custom-poll-create.component';
import { DuelNoticeComponent } from '../duel-notice/duel-notice.component';
import { QuestionExtrasComponent, daysFromToday } from '../question-extras/question-extras.component';
import { SettingSwitchComponent } from '../setting-switch/setting-switch.component';
import { UserNameComponent } from '../../../../shared/components/user-name/user-name.component';
import { GlyphComponent } from '../../../../shared/components/glyph/glyph.component';
import { CoinTextComponent } from '../../../../shared/components/coin/coin-text.component';
import { CoinBadgeComponent } from '../../../../shared/components/coin/coin-badge.component';

// Placeholder hint shown in the question text input, tailored to the selected type.
const TEXT_PLACEHOLDERS: Record<QuestionType, TranslationKey> = {
  [QuestionType.Superlative]: 'createQuestion.placeholders.superlative',
  [QuestionType.CustomPoll]: 'createQuestion.placeholders.customPoll',
  [QuestionType.Deathmatch]: 'createQuestion.placeholders.deathmatch',
  [QuestionType.Scale]: 'createQuestion.placeholders.scale',
  [QuestionType.SecretPairing]: 'createQuestion.placeholders.secretPairing',
  [QuestionType.OpenText]: 'createQuestion.placeholders.openText',
};

const TEXT_MIN_LENGTH = 3;
const TEXT_MAX_LENGTH = 200;

// Question creation form (rama 8; two steps since 1.36.0). Step 1 is the question: its type,
// its text and what the type needs (options, teams, who is rated). Step 2 is how it plays and
// how it goes out: the type's settings, the extras (§17.19) and the actions — choose it for
// tomorrow (daily/select), save it to the pool (POST /questions) or pay to launch it right now
// as a flash (rama 44). Extras on a daily/pool question are paid when it's created.
// The types whose answers are people, so voting for yourself is possible (§4.6).
const NO_SELF_VOTE_TYPES: QuestionType[] = [
  QuestionType.Superlative,
  QuestionType.SecretPairing,
  QuestionType.Deathmatch,
];

type PayAction = 'select' | 'save' | 'flash';

@Component({
  selector: 'app-create-question',
  // Never wider than where it's placed: the step-2 summary keeps the question on one line.
  host: { class: 'block min-w-0' },
  imports: [
    NgTemplateOutlet,
    CoinTextComponent,
    CoinBadgeComponent,
    GlyphComponent,
    HlmButtonImports,
    HlmFieldImports,
    HlmTextareaImports,
    HlmSpinnerImports,
    HlmAlertDialogImports,
    NgIcon,
    DeathmatchCreateComponent,
    ScaleCreateComponent,
    CustomPollCreateComponent,
    DuelNoticeComponent,
    QuestionExtrasComponent,
    SettingSwitchComponent,
    UserNameComponent,
  ],
  providers: [provideIcons({ lucideZap })],
  templateUrl: './create-question.component.html',
})
export class CreateQuestionComponent {
  private readonly dailyService = inject(DailyService);
  private readonly questionsService = inject(QuestionsService);
  private readonly authService = inject(AuthService);
  private readonly i18n = inject(I18nService);
  protected readonly t = this.i18n.t;

  public readonly groupId = input.required<number>();
  public readonly members = input.required<GroupMember[]>();

  // Hide the "select for tomorrow" path when the current user isn't today's selector
  // (the backend rejects daily/select from anyone else) — only "save to pool" applies then.
  public readonly showSelectButton = input(true);
  // «+N 🪙» on «Elegir para mañana» while writing it still pays the selector (§17.17).
  public readonly selectReward = input<number | null>(null);
  // Opened from the group's "Lanzar flash" button (§17.15): launching is the only action.
  public readonly flashOnly = input(false);

  // Pre-fill the form when editing an already-chosen question (Scale / CustomPoll).
  // Deathmatch uses the dedicated assign-teams step in the parent dialog instead.
  public readonly initialValue = input<QuestionToVote | null>(null);

  // When set, selectForTomorrow() updates this question's content in place instead of
  // creating a new entity — avoids duplicates when editing a pending question.
  public readonly overwriteQuestionId = input<number | null>(null);

  // Emitted after a successful select-for-tomorrow or save-to-pool
  public readonly selected = output<SelectResponse>();
  public readonly savedToPool = output<void>();
  public readonly flashLaunched = output<LaunchFlashResponse>();

  // ── Steps ──
  protected readonly step = signal<1 | 2>(1);
  private readonly movedBack = signal(false);
  protected readonly stepAnimation = computed(() =>
    this.movedBack() ? 'motion-safe:animate-step-back' : this.step() === 2 ? 'motion-safe:animate-step-next' : '',
  );

  // ── Extras (§17.19): combinable, paid in coins; on a flash as on any other question ──
  protected readonly anonymousAuthor = signal(false);
  protected readonly anonymousVotes = signal(false);
  protected readonly capsuleOpensOn = signal<string | null>(null);
  protected readonly capsuleDays = computed(() => {
    const value = this.capsuleOpensOn();
    return value ? daysFromToday(value) : null;
  });
  protected readonly addOnsPrice = computed(() =>
    this.overwriteQuestionId()
      ? 0
      : (this.anonymousAuthor() ? FLASH_ANONYMOUS_AUTHOR_PRICE : 0) +
        (this.anonymousVotes() ? FLASH_ANONYMOUS_VOTES_PRICE : 0) +
        (this.capsuleOpensOn() ? FLASH_CAPSULE_PRICE : 0),
  );
  private readonly balance = computed(() => this.authService.currentUser()?.coins ?? 0);
  protected readonly extrasMissing = computed(() => Math.max(0, this.addOnsPrice() - this.balance()));
  protected readonly capsuleOpeningLabel = computed(() => {
    const value = this.capsuleOpensOn();
    if (!value) return '';
    const [y, m, d] = value.split('-').map(Number);
    return this.i18n.formatDate(new Date(y, m - 1, d, 12), { day: 'numeric', month: 'long', year: 'numeric' });
  });

  // Flash questions bought ahead in the shop (rama 45) launch without charging the base price;
  // the extras are paid on top either way.
  protected readonly ownedFlashes = computed(
    () => (this.authService.currentUser()?.inventory ?? EMPTY_INVENTORY).flashQuestion,
  );
  protected readonly flashPrice = computed(
    () => (this.ownedFlashes() > 0 ? 0 : FLASH_QUESTION_PRICE) + this.addOnsPrice(),
  );
  protected readonly flashMissing = computed(() => Math.max(0, this.flashPrice() - this.balance()));

  protected readonly QuestionType = QuestionType;
  protected readonly QUESTION_TYPE_LABELS = QUESTION_TYPE_LABELS;
  protected readonly QUESTION_TYPE_GLYPH = QUESTION_TYPE_GLYPH;
  // Superlativo first — it's the default, and the most intuitive type to start with.
  protected readonly types = [
    QuestionType.Superlative,
    QuestionType.CustomPoll,
    QuestionType.Scale,
    QuestionType.Deathmatch,
    QuestionType.SecretPairing,
    QuestionType.OpenText,
  ];

  protected readonly text = signal('');
  protected readonly textTouched = signal(false);
  protected readonly type = signal<QuestionType>(QuestionType.Superlative);

  // Per-type state, shared via two-way bindings with the per-type sub-forms
  protected readonly allowNobody = signal(false);
  protected readonly blacklistedUserIds = signal<number[]>([]);
  protected readonly showExclude = signal(false);
  protected readonly teams = signal<number[][]>([[], []]);
  protected readonly targetUserId = signal<number | null>(null);
  protected readonly options = signal<string[]>(['', '']);
  protected readonly minSelections = signal(1);
  protected readonly maxSelections = signal(1);
  protected readonly allowOther = signal(false);
  // "Nadie puede votarse a sí mismo" (§4.6) — kept across type changes, sent only where it applies
  protected readonly noSelfVote = signal(false);
  protected readonly supportsNoSelfVote = computed(() => NO_SELF_VOTE_TYPES.includes(this.type()));
  // Scale and Open Text have no settings: step 2 shows only the extras and the actions.
  protected readonly hasSettings = computed(
    () => this.supportsNoSelfVote() || this.type() === QuestionType.CustomPoll,
  );
  protected readonly multipleAnswers = computed(() => this.maxSelections() > 1);

  // Who can be left out of a Superlative: everyone but you (§9).
  protected readonly excludable = computed(() => {
    const me = Number(this.authService.currentUser()?.id);
    return this.members().filter((m) => m.id !== me);
  });

  protected readonly typeTouched = signal(false);
  protected readonly submitting = signal(false);
  protected readonly pendingAction = signal<PayAction | null>(null);
  protected readonly error = signal<string | null>(null);

  constructor() {
    effect(
      () => {
        const v = this.initialValue();
        if (!v) return;
        this.text.set(v.text);
        this.type.set(v.type);
        if (v.type === QuestionType.CustomPoll && v.options.length > 0) {
          this.options.set(v.options.map((o) => o.text));
          if (v.minSelections != null) this.minSelections.set(v.minSelections);
          if (v.maxSelections != null) this.maxSelections.set(v.maxSelections);
          this.allowOther.set(v.allowOther);
        }
      },
      { allowSignalWrites: true },
    );
    // Turning «Dejar fuera a alguien» off forgets who was left out.
    effect(
      () => {
        if (!this.showExclude()) this.blacklistedUserIds.set([]);
      },
      { allowSignalWrites: true },
    );
  }

  protected readonly placeholder = computed(() => this.t(TEXT_PLACEHOLDERS[this.type()]));
  protected readonly description = computed(() => this.t(QUESTION_TYPE_DESCRIPTIONS[this.type()]));

  protected readonly textValid = computed(() => {
    const length = this.text().trim().length;
    return length >= TEXT_MIN_LENGTH && length <= TEXT_MAX_LENGTH;
  });

  private readonly filledOptions = computed(() => this.options().filter((o) => o.trim().length > 0));

  // What step 1 asks for: the teams, or every poll option filled (at least 2).
  private readonly stepOneTypeError = computed((): TranslationKey | null => {
    switch (this.type()) {
      case QuestionType.Deathmatch:
        return this.teams().length >= 2 &&
          this.teams().length <= 4 &&
          this.teams().every((team) => team.length >= 1 && team.length <= 4)
          ? null
          : 'createQuestion.teamsEmpty';
      case QuestionType.CustomPoll:
        if (this.filledOptions().length < this.options().length) return 'createQuestion.fillOptions';
        if (this.filledOptions().length < 2) return 'createQuestion.minOptions';
        return null;
      default:
        return null;
    }
  });

  // Step 2: the poll's answer limits.
  private readonly limitsError = computed((): TranslationKey | null => {
    if (this.type() !== QuestionType.CustomPoll) return null;
    if (this.minSelections() < 1 || this.minSelections() > this.maxSelections()) return 'createQuestion.minOverMax';
    if (this.maxSelections() > this.filledOptions().length) return 'createQuestion.maxOverOptions';
    return null;
  });

  protected readonly stepOneError = computed((): TranslationKey | null =>
    !this.textValid() ? 'createQuestion.writeToContinue' : this.stepOneTypeError(),
  );
  protected readonly isValid = computed(() => !this.stepOneError() && !this.limitsError());
  protected readonly typeError = computed((): TranslationKey | null =>
    this.typeTouched() ? (this.stepOneTypeError() ?? this.limitsError()) : null,
  );

  onTypeChange(value: QuestionType) {
    this.type.set(value);
  }

  onTextChange(value: string) {
    this.text.set(value);
  }

  next() {
    this.textTouched.set(true);
    this.typeTouched.set(true);
    if (this.stepOneError()) return;
    this.movedBack.set(false);
    this.step.set(2);
  }

  back() {
    this.movedBack.set(true);
    this.step.set(1);
  }

  // «Varias respuestas»: on lets everyone tick every option; off goes back to one answer.
  setMultipleAnswers(on: boolean) {
    this.minSelections.set(1);
    this.maxSelections.set(on ? Math.max(2, this.filledOptions().length) : 1);
  }

  toggleExcluded(id: number) {
    const current = this.blacklistedUserIds();
    this.blacklistedUserIds.set(current.includes(id) ? current.filter((x) => x !== id) : [...current, id]);
  }

  // «Elegir para mañana» / «Guardar»: with extras, ask before paying for them.
  askPay(action: 'select' | 'save', dialog: HlmAlertDialog) {
    this.typeTouched.set(true);
    if (!this.isValid()) return;
    this.pendingAction.set(action);
    if (this.addOnsPrice() > 0) dialog.open();
    else this.runPending();
  }

  runPending() {
    if (this.pendingAction() === 'select') this.selectForTomorrow();
    else if (this.pendingAction() === 'save') this.saveToPool();
  }

  selectForTomorrow() {
    const overwriteId = this.overwriteQuestionId();
    this.pendingAction.set('select');
    this.submit((dto) =>
      this.dailyService
        .select(this.groupId(), {
          newQuestion: dto,
          overwriteQuestionId: overwriteId,
        })
        .subscribe({
          next: (res) => {
            this.paidExtras();
            this.selected.emit(res);
          },
          error: (err) => this.handleError(err),
        }),
    );
  }

  saveToPool() {
    this.pendingAction.set('save');
    this.submit((dto) =>
      this.questionsService.create(this.groupId(), dto).subscribe({
        next: () => {
          this.paidExtras();
          this.savedToPool.emit();
        },
        error: (err) => this.handleError(err),
      }),
    );
  }

  // The form is checked before asking: the confirmation only shows for a valid question.
  askLaunchFlash(dialog: HlmAlertDialog) {
    this.typeTouched.set(true);
    if (this.isValid()) dialog.open();
  }

  launchFlash() {
    this.pendingAction.set('flash');
    // A flash carries its extras as options, not on the question (§17.19).
    this.submit(
      (dto) =>
        this.dailyService
          .launchFlash(this.groupId(), dto, this.ownedFlashes() > 0, {
            anonymousAuthor: this.anonymousAuthor(),
            anonymousVotes: this.anonymousVotes(),
            capsuleOpensOn: this.capsuleOpensOn(),
          })
          .subscribe({
            next: (res) => {
              this.submitting.set(false);
              this.authService.patchCurrentUser({ coins: res.balance, inventory: res.inventory });
              this.flashLaunched.emit(res);
            },
            error: (err) => this.handleError(err),
          }),
      false,
    );
  }

  // The extras were charged by the server: the balance in the header follows.
  private paidExtras() {
    this.submitting.set(false);
    const paid = this.addOnsPrice();
    if (paid > 0) this.authService.patchCurrentUser({ coins: Math.max(0, this.balance() - paid) });
  }

  private submit(run: (dto: CreateQuestion) => void, withExtras = true) {
    this.textTouched.set(true);
    this.typeTouched.set(true);
    if (!this.isValid()) return;

    this.error.set(null);
    this.submitting.set(true);
    run(this.buildDto(withExtras));
  }

  private handleError(err: unknown) {
    this.submitting.set(false);
    this.error.set(apiErrorMessage(err, this.t('createQuestion.failed')));
  }

  private buildDto(withExtras: boolean): CreateQuestion {
    const type = this.type();
    const extras = withExtras && !this.overwriteQuestionId();

    return {
      text: this.text().trim(),
      type,
      allowNobody: type === QuestionType.Superlative ? this.allowNobody() : false,
      blacklistedUserIds: type === QuestionType.Superlative ? this.blacklistedUserIds() : [],
      targetUserId: type === QuestionType.Scale ? this.targetUserId() : null,
      minSelections:
        type === QuestionType.SecretPairing
          ? 2
          : type === QuestionType.CustomPoll
            ? this.minSelections()
            : null,
      maxSelections:
        type === QuestionType.SecretPairing
          ? 2
          : type === QuestionType.CustomPoll
            ? this.maxSelections()
            : null,
      allowOther: type === QuestionType.CustomPoll ? this.allowOther() : false,
      teams: type === QuestionType.Deathmatch ? this.teams() : [],
      noSelfVote: this.supportsNoSelfVote() && this.noSelfVote(),
      anonymousAuthor: extras && this.anonymousAuthor(),
      anonymousVotes: extras && this.anonymousVotes(),
      capsuleDays: extras ? this.capsuleDays() : null,
      options:
        type === QuestionType.CustomPoll
          ? this.filledOptions()
              .map((text) => text.trim())
              .map((text) => ({ text }))
          : [],
    };
  }
}
