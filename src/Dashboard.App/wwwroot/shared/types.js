// JSDoc typedefs mirroring the C# records in Dashboard.Core/Models. Import with:
//   /** @typedef {import('../../shared/types.js').PullRequest} PullRequest */

/**
 * Dashboard.Core.Models.PullRequest
 * @typedef {Object} PullRequest
 * @property {number} number
 * @property {string} title
 * @property {string} author     GitHub login
 * @property {string} url
 * @property {string} updatedAt  ISO 8601
 * @property {string} repo       owner/name
 * @property {boolean} isDraft
 * @property {'approved' | 'changes_requested' | 'review_required' | null} review
 * @property {'success' | 'failure' | 'pending' | null} checks  CI state of the head commit
 */

/**
 * Dashboard.Core.Models.PullRequestFeed (GET /api/prs, push prs.updated)
 * @typedef {Object} PullRequestFeed
 * @property {PullRequest[]} reviewRequested  open PRs asking for your review
 * @property {PullRequest[]} mine             your open PRs (minus any already under reviewRequested)
 * @property {string[]} errors                GitHub errors returned next to partial results
 */

/**
 * Envelope posted by ViewForm.Push(topic, data).
 * @typedef {Object} PushMessage
 * @property {string} topic
 * @property {unknown} data
 */

/**
 * MinShell.Rules.WindowRule (rules.json). Absent and null fields mean "not set".
 * @typedef {Object} WindowRule
 * @property {string | null} [name]
 * @property {{ process?: string | null, class?: string | null, title?: string | null }} match
 * @property {number | null} [workspace]  1-based
 * @property {number | 'primary' | null} [monitor]  1-based, left to right then top to bottom
 * @property {boolean} [sticky]
 * @property {boolean} [ignore]
 * @property {string | null} [snap]
 * @property {boolean} [maximize]
 */

/**
 * @typedef {Object} RulesDocument
 * @property {WindowRule[]} rules
 */

/**
 * MinShell.Rules.ManagedWindowDto (GET /api/windows)
 * @typedef {Object} ManagedWindow
 * @property {string} hwnd  "0x1A2B"
 * @property {string} process
 * @property {string} class
 * @property {string} title
 * @property {number | null} workspace  1-based
 * @property {number | null} monitor    1-based
 * @property {boolean} sticky
 */

export {};

/**
 * Dashboard.App.Web.AppsEndpoints.AppItem (GET /api/apps)
 * @typedef {Object} AppItem
 * @property {string} id      stable; POST /api/apps/launch takes it
 * @property {string} name
 * @property {string} path
 * @property {string | null} args
 * @property {boolean} admin  launches elevated
 * @property {string} icon    URL of the icon PNG
 */
