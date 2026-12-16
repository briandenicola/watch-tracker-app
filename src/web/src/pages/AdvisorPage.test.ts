import { flushPromises, mount } from '@vue/test-utils'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import AdvisorPage from './AdvisorPage.vue'
import type { AdvisorChatState } from '@/types'

const advisorApi = vi.hoisted(() => ({
  getAdvisorChat: vi.fn(),
  startAdvisorSession: vi.fn(),
  postAdvisorMessage: vi.fn(),
  waitForAdvisorReply: vi.fn(),
  saveAdvisorFeedback: vi.fn(),
  removeAdvisorFeedback: vi.fn(),
  addAdvisorRecommendationToWishlist: vi.fn(),
}))

vi.mock('@/services/advisor', () => advisorApi)
vi.mock('@/services/watchPatrol', () => ({
  getWatchPatrolStatus: vi.fn().mockResolvedValue({ connected: false }),
}))
vi.mock('@/services/jobs', () => ({
  waitingJobs: () => [],
  stopJob: vi.fn(),
}))
vi.mock('@/stores/auth', () => ({
  useAuthStore: () => ({ isAdmin: true }),
}))

const chatState: AdvisorChatState = {
  configured: true,
  session: {
    id: 3,
    createdAt: '2026-08-21T12:00:00Z',
    updatedAt: '2026-08-21T12:00:00Z',
    messages: [
      {
        id: 9,
        role: 'Assistant',
        content: 'A grounded recommendation.',
        status: 'Done',
        citations: [],
        followUps: [],
        toolActivity: [],
        createdAt: '2026-08-21T12:00:00Z',
        recommendationCards: [
          {
            provider: 'eBay',
            providerItemId: 'item-1',
            title: 'Hamilton Khaki Field',
            itemUrl: 'https://example.test/item-1',
            price: 995,
            currency: 'USD',
            reasons: ['Fills a field-watch gap.'],
          },
        ],
      },
    ],
  },
}

describe('Advisor recommendation actions', () => {
  beforeEach(() => {
    vi.clearAllMocks()
    advisorApi.getAdvisorChat.mockResolvedValue(structuredClone(chatState))
  })

  it('renders provider evidence as inert text rather than model-supplied HTML', async () => {
    const state = structuredClone(chatState)
    state.session.messages[0]!.toolActivity = [{
      tool: 'watchpatrol_call',
      status: 'completed',
      durationMs: 20,
      evidence: '{"median":1250,"text":"<script>untrusted()</script>"}',
    }]
    advisorApi.getAdvisorChat.mockResolvedValue(state)
    const wrapper = mount(AdvisorPage)
    await flushPromises()
    expect(wrapper.get('details pre').text()).toContain('"median":1250')
    expect(wrapper.get('details pre').text()).toContain('<script>untrusted()</script>')
    expect(wrapper.find('details script').exists()).toBe(false)
  })

  it('adds the persisted recommendation identity to the wishlist', async () => {
    advisorApi.addAdvisorRecommendationToWishlist.mockResolvedValue({
      added: true,
      watchId: 12,
      message: 'Added to your wishlist.',
    })
    const wrapper = mount(AdvisorPage)
    await flushPromises()
    expect(wrapper.text()).toContain('This saved result is stale')

    await findButton(wrapper, 'Add to wishlist').trigger('click')
    await flushPromises()

    expect(advisorApi.addAdvisorRecommendationToWishlist)
      .toHaveBeenCalledWith(9, 'eBay', 'item-1')
    expect(wrapper.text()).toContain('Added to your wishlist.')
  })

  it('saves, updates, and clears recommendation feedback', async () => {
    advisorApi.saveAdvisorFeedback.mockResolvedValue({
      id: 44,
      kind: 'Helpful',
      notes: null,
      updatedAt: '2026-08-21T12:01:00Z',
    })
    advisorApi.removeAdvisorFeedback.mockResolvedValue(undefined)
    const wrapper = mount(AdvisorPage)
    await flushPromises()

    await findButton(wrapper, 'Helpful').trigger('click')
    await flushPromises()

    expect(advisorApi.saveAdvisorFeedback)
      .toHaveBeenCalledWith(9, 'eBay', 'item-1', 'Helpful', '')
    expect(wrapper.text()).toContain('Feedback saved for future recommendations.')

    await findButton(wrapper, 'Clear').trigger('click')
    await flushPromises()

    expect(advisorApi.removeAdvisorFeedback).toHaveBeenCalledWith(44)
    expect(wrapper.text()).toContain('Feedback cleared.')
  })
})

describe('Advisor replies generated in the background', () => {
  beforeEach(() => {
    vi.clearAllMocks()
  })

  function withTurn(content: string, status: 'Running' | 'Error', answer = ''): AdvisorChatState {
    const state = structuredClone(chatState)
    state.session.messages.push(
      { ...state.session.messages[0]!, id: 10, role: 'User', content, recommendationCards: [] },
      { ...state.session.messages[0]!, id: 11, role: 'Assistant', content: answer, status, recommendationCards: [] },
    )
    return state
  }

  it('shows a reply that was running before a reload, then its answer', async () => {
    let finish!: (state: AdvisorChatState) => void
    advisorApi.getAdvisorChat.mockResolvedValue({
      ...withTurn('Any coin-dial watches?', 'Running'),
      pendingReply: { id: 'j1', kind: 'advisor-reply', running: true, startedAt: '2026-08-21T12:02:00Z' },
    })
    advisorApi.waitForAdvisorReply.mockReturnValue(new Promise((resolve) => { finish = resolve }))
    const wrapper = mount(AdvisorPage)
    await flushPromises()

    expect(wrapper.text()).toContain('Any coin-dial watches?')
    expect(wrapper.find('[data-test="reply-running"]').exists()).toBe(true)

    const done = withTurn('Any coin-dial watches?', 'Running')
    done.session.messages[2]!.status = 'Done'
    done.session.messages[2]!.content = 'Two of them.'
    finish(done)
    await flushPromises()

    expect(wrapper.find('[data-test="reply-running"]').exists()).toBe(false)
    expect(wrapper.text()).toContain('Two of them.')
    expect(advisorApi.postAdvisorMessage).not.toHaveBeenCalled()
  })

  it('shows a failed reply in the conversation and asks the question again', async () => {
    advisorApi.getAdvisorChat.mockResolvedValue(
      withTurn('Any coin-dial watches?', 'Error', 'The collection advisor returned an empty response.'),
    )
    const accepted = { ...withTurn('Any coin-dial watches?', 'Running'), pendingReply: null }
    advisorApi.postAdvisorMessage.mockResolvedValue(accepted)
    advisorApi.waitForAdvisorReply.mockResolvedValue(accepted)
    const wrapper = mount(AdvisorPage)
    await flushPromises()

    expect(wrapper.get('[data-test="reply-error"]').text())
      .toContain('The collection advisor returned an empty response.')
    await findButton(wrapper, 'Try again').trigger('click')
    await flushPromises()

    expect(advisorApi.postAdvisorMessage).toHaveBeenCalledWith(3, 'Any coin-dial watches?')
  })

  it('gives the question back when sending it fails', async () => {
    advisorApi.getAdvisorChat.mockResolvedValue(structuredClone(chatState))
    advisorApi.postAdvisorMessage.mockRejectedValue(new Error('offline'))
    const wrapper = mount(AdvisorPage)
    await flushPromises()

    await wrapper.get('#advisor-message').setValue('Any coin-dial watches?')
    await findButton(wrapper, 'Send').trigger('click')
    await flushPromises()

    expect(advisorApi.postAdvisorMessage).toHaveBeenCalledWith(3, 'Any coin-dial watches?')
    expect(findButton(wrapper, 'Try again').exists()).toBe(true)
    expect((wrapper.get('#advisor-message').element as HTMLTextAreaElement).value)
      .toBe('Any coin-dial watches?')
  })
})

function findButton(
  wrapper: ReturnType<typeof mount>,
  label: string,
) {
  const button = wrapper.findAll('button').find(candidate => candidate.text() === label)
  if (!button) throw new Error(`Button not found: ${label}`)
  return button
}
