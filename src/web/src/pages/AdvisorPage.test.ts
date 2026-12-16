import { flushPromises, mount } from '@vue/test-utils'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import AdvisorPage from './AdvisorPage.vue'
import type { AdvisorChatState } from '@/types'

const advisorApi = vi.hoisted(() => ({
  getAdvisorChat: vi.fn(),
  startAdvisorSession: vi.fn(),
  sendAdvisorMessage: vi.fn(),
  waitForAdvisorReply: vi.fn(),
  saveAdvisorFeedback: vi.fn(),
  removeAdvisorFeedback: vi.fn(),
  addAdvisorRecommendationToWishlist: vi.fn(),
}))

vi.mock('@/services/advisor', () => advisorApi)
vi.mock('@/services/watchPatrol', () => ({
  getWatchPatrolStatus: vi.fn().mockResolvedValue({ connected: false }),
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

  it('shows the question and waits for a reply that was running before a reload', async () => {
    let finish!: (state: AdvisorChatState) => void
    advisorApi.getAdvisorChat.mockResolvedValue({
      ...structuredClone(chatState),
      pendingReply: { running: true, message: 'Any coin-dial watches?', startedAt: '2026-08-21T12:02:00Z' },
    })
    advisorApi.waitForAdvisorReply.mockReturnValue(new Promise((resolve) => { finish = resolve }))
    const wrapper = mount(AdvisorPage)
    await flushPromises()

    expect(wrapper.get('[data-test="pending-message"]').text()).toBe('Any coin-dial watches?')
    expect(wrapper.text()).toContain('Checking your collection and approved sources')

    finish(structuredClone(chatState))
    await flushPromises()

    expect(wrapper.find('[data-test="pending-message"]').exists()).toBe(false)
    expect(advisorApi.sendAdvisorMessage).not.toHaveBeenCalled()
  })

  it('shows why a background reply failed and offers to try again', async () => {
    const { GenerationError } = await import('@/utils/backgroundJob')
    advisorApi.getAdvisorChat.mockResolvedValue(structuredClone(chatState))
    advisorApi.sendAdvisorMessage.mockRejectedValue(
      new GenerationError('The collection advisor returned an empty response.'),
    )
    const wrapper = mount(AdvisorPage)
    await flushPromises()

    await wrapper.get('#advisor-message').setValue('Any coin-dial watches?')
    await findButton(wrapper, 'Send').trigger('click')
    await flushPromises()

    expect(advisorApi.sendAdvisorMessage).toHaveBeenCalledWith(3, 'Any coin-dial watches?')
    expect(wrapper.text()).toContain('The collection advisor returned an empty response.')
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
