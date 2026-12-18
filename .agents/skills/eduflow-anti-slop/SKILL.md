---
name: eduflow-anti-slop
description: Use for EduFlow Vue UI design, implementation and visual review. Enforces the approved Soft Premium light-only design, token consistency, responsiveness, accessibility and MVP scope.
---

# EduFlow UI quality
Use only on UI tasks, not on backend or database-only tasks. Read docs/DESIGN.md and docs/design/VISUAL_SPEC.md, COMPONENTS.md, RESPONSIVE.md, ANTI_SLOP.md, MVP_CORRECTIONS.md and ACCEPTANCE.md. Open the matching design references from INDEX.md. Read relevant PRD/business/security rules only as needed.

1. Identify task scope, matching routes and screenshots. Use existing Vue components and tokens; do not redesign or change backend contracts without agreement.
2. Implement real semantic controls and every relevant UI state. Never create fake data in production, dead actions, decorative filler, pro upsells or chat.
3. Review at 1440 and 390 CSS px and check 320/1280, keyboard, focus, loading/error/empty, overflow and contrast. Use existing Playwright/browser tools when available; otherwise explicitly report unverified visual checks.
4. Fix real issues, run relevant tests, report changed files, exact visual checks and tradeoffs. No commit, push, merge or deploy without user approval. No external script installation.
