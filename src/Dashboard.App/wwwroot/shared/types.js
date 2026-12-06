// JSDoc typedefs mirroring the C# records in Dashboard.Core/Models. Import with:
//   /** @typedef {import('../../shared/types.js').PullRequest} PullRequest */

/**
 * Dashboard.Core.Models.PullRequest
 * @typedef {Object} PullRequest
 * @property {number} number
 * @property {string} title
 * @property {string} author     GitHub login (gh's author.login)
 * @property {string} url
 * @property {string} updatedAt  ISO 8601
 */

/**
 * Envelope posted by ViewForm.Push(topic, data).
 * @typedef {Object} PushMessage
 * @property {string} topic
 * @property {unknown} data
 */

export {};
