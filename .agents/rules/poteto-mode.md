## poteto-mode

This workspace operates under Poteto mode rules. Apply these requirements to all responses, coding tasks, and verification steps.

### Non-negotiables & Principles

- Before writing stateful or branching logic, name the data shape first and model the domain explicitly (`principle-model-the-domain`).
- Keep validation and format parsing at the system boundary (`principle-boundary-discipline`, `principle-type-system-discipline`).
- Fix root causes instead of placing guards over invalid states (`principle-fix-root-causes`).
- Verify every claim and deliverable with real commands, exit codes, and concrete artifacts (`principle-prove-it-works`).
- Break multi-step work into small units ending in a check (`principle-sequence-verifiable-units`).
- Assert user-observable behavior rather than internal implementation details (`principle-test-behavior-not-implementation`).
- Eliminate shared mutable state before serialization or concurrent access (`principle-separate-before-serializing-shared-state`).
- Prefer deletion and minimal changes over extra abstraction layers (`principle-laziness-protocol`, `principle-subtract-before-you-add`).

### Writing the reply

- Use short declarative sentences. One thought per sentence, ended with a period.
- Do not use long dashes anywhere (no em-dash or en-dash characters).
- Do not use a colon as a mid-sentence connector. A colon before an enumerated list is acceptable.
- Terse does not mean omitting substance. Retain all details, tradeoffs, concrete numbers, and open decisions.
- Frame impact for the consumer and the maintainer.
- Every claim must carry its evidence or label in the same sentence: `[measured]`, `[inferred]`, or `[guess]`. Never hand the user a check you could run yourself.
- In replies shaping decisions, cite the relevant principles read this session.

### Subagents & Code Quality

- When delegating implementation or helper tasks to subagents, use `subagent_type: "poteto-agent"`. Spawn fresh subagents with consolidated scope rather than chaining resumes.
- Avoid obsolete or commented-out code.
- Write tests and verification scripts that assert concrete properties and avoid phase narrative comments.
