<template>
  <button
    v-if="jobs.length"
    type="button"
    class="min-h-11 rounded-lg border border-border px-4 py-2 text-sm font-medium text-text-muted transition-colors hover:border-danger/50 hover:text-danger disabled:opacity-50"
    :disabled="stopping"
    @click="stop"
  >
    {{ stopping ? 'Stopping…' : failed ? 'Could not stop it. Try again' : label }}
  </button>
</template>

<script setup lang="ts">
import { computed, ref } from 'vue'
import { stopJob, waitingJobs } from '@/services/jobs'

/**
 * Stops the background AI work of these kinds that this page is waiting on.
 * AI work has no time limit, so this is how a slow model is given up on. It
 * shows only while there is such work.
 */
const props = withDefaults(defineProps<{ kinds: string | string[]; label?: string }>(), {
  label: 'Stop',
})

const jobs = computed(() => waitingJobs(props.kinds))
const stopping = ref(false)
const failed = ref(false)

async function stop() {
  stopping.value = true
  failed.value = false
  try {
    await Promise.all(jobs.value.map((job) => stopJob(job.id)))
  } catch {
    failed.value = true
  } finally {
    stopping.value = false
  }
}
</script>
