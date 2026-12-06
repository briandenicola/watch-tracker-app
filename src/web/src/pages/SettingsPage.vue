<template>
  <div>
    <h2 class="font-display text-2xl font-semibold text-text mb-6">Settings</h2>

    <div v-if="loading" class="flex items-center justify-center py-20">
      <div class="w-8 h-8 border-2 border-accent border-t-transparent rounded-full animate-spin" />
    </div>

    <div v-else class="space-y-8">
      <!-- Profile Section -->
      <section class="bg-bg-card border border-border rounded-xl p-4">
        <h3 class="text-lg font-medium text-text mb-4">Profile</h3>

        <!-- Avatar -->
        <div class="flex items-center gap-4 mb-4">
          <div class="w-16 h-16 rounded-full bg-bg-surface border border-border overflow-hidden flex items-center justify-center">
            <img v-if="profileImage" :src="profileImage" class="w-full h-full object-cover" />
            <span v-else class="text-2xl text-text-muted">👤</span>
          </div>
          <div class="flex gap-2">
            <label class="px-4 py-2 bg-accent hover:bg-accent-hover text-bg text-sm font-medium rounded-lg transition-colors cursor-pointer">
              Upload Photo
              <input type="file" accept="image/*" class="hidden" @change="handleAvatarUpload" />
            </label>
            <button
              v-if="profileImage"
              @click="handleAvatarDelete"
              class="px-4 py-2 bg-bg-surface border border-danger/50 text-danger text-sm rounded-lg hover:bg-danger/10 transition-colors"
            >
              Remove
            </button>
          </div>
        </div>
        <p v-if="avatarMsg" class="text-sm mb-3" :class="avatarMsg.includes('Error') ? 'text-danger' : 'text-success'">{{ avatarMsg }}</p>

        <!-- Username -->
        <form @submit.prevent="handleUsernameChange" class="flex gap-2">
          <input
            v-model="newUsername"
            placeholder="New username"
            class="flex-1 px-4 py-3 bg-bg-surface border border-border rounded-lg text-text placeholder:text-text-muted focus:outline-none focus:border-accent transition-colors"
          />
          <button
            type="submit"
            :disabled="!newUsername || savingUsername"
            class="px-4 py-2 bg-accent hover:bg-accent-hover text-bg text-sm font-medium rounded-lg transition-colors disabled:opacity-50"
          >
            {{ savingUsername ? 'Saving...' : 'Update' }}
          </button>
        </form>
        <p v-if="usernameMsg" class="text-sm mt-2" :class="usernameMsg.includes('Error') ? 'text-danger' : 'text-success'">{{ usernameMsg }}</p>
      </section>

      <!-- Appearance Section -->
      <section class="bg-bg-card border border-border rounded-xl p-4">
        <h3 class="text-lg font-medium text-text mb-4">Appearance</h3>
        <div v-for="group in themeGroups" :key="group.label" class="mb-4 last:mb-0">
          <p class="text-xs uppercase tracking-wide text-text-muted mb-2">{{ group.label }}</p>
          <div class="grid grid-cols-2 sm:grid-cols-3 gap-2">
            <button
              v-for="id in group.themes"
              :key="id"
              @click="theme.setTheme(id)"
              class="flex items-center gap-2 px-3 py-3 border rounded-lg text-sm font-medium transition-colors text-left"
              :class="theme.mode.value === id
                ? 'border-accent bg-accent/10 text-accent'
                : 'border-border bg-bg-surface text-text-secondary hover:border-accent/50'"
            >
              <span class="flex shrink-0 w-6 h-4 rounded-full overflow-hidden border border-border" aria-hidden="true">
                <span v-for="(color, i) in swatchFor(id)" :key="i" class="flex-1" :style="{ backgroundColor: color }" />
              </span>
              <span class="truncate">{{ THEME_LABELS[id] }}</span>
            </button>
          </div>
        </div>
      </section>

      <LabelsSettingsSection />

      <!-- Collection Preferences Section -->
      <section class="bg-bg-card border border-border rounded-xl p-4">
        <h3 class="text-lg font-medium text-text mb-4">Collection</h3>
        <label class="text-sm text-text-secondary mb-2 block">Collection Default Sort</label>
        <div class="flex gap-2 flex-wrap">
          <button
            v-for="opt in collectionSortOptions"
            :key="opt.value"
            @click="preferences.setCollectionDefaultSort(opt.value)"
            class="px-4 py-2.5 border rounded-lg text-sm font-medium transition-colors"
            :class="preferences.prefs.value.collectionDefaultSort === opt.value
              ? 'border-accent bg-accent/10 text-accent'
              : 'border-border bg-bg-surface text-text-secondary hover:border-accent/50'"
          >
            {{ opt.label }}
          </button>
        </div>

        <div class="mt-5 pt-5 border-t border-border">
          <label class="text-sm text-text-secondary mb-2 block">Wish List Default Sort</label>
          <div class="flex gap-2 flex-wrap">
            <button
              v-for="opt in wishlistSortOptions"
              :key="opt.value"
              @click="preferences.setWishlistDefaultSort(opt.value)"
              class="px-4 py-2.5 border rounded-lg text-sm font-medium transition-colors"
              :class="preferences.prefs.value.wishlistDefaultSort === opt.value
                ? 'border-accent bg-accent/10 text-accent'
                : 'border-border bg-bg-surface text-text-secondary hover:border-accent/50'"
            >
              {{ opt.label }}
            </button>
          </div>
        </div>

        <div class="mt-5 pt-5 border-t border-border">
          <label class="text-sm text-text-secondary mb-2 block">Storage Locations</label>
          <div v-if="storageLocations.length" class="space-y-2 mb-3">
            <div v-for="location in storageLocations" :key="location" class="flex flex-wrap items-center gap-3 px-3 py-2 bg-bg-surface border border-border rounded-lg text-sm text-text-secondary">
              <form v-if="renamingLocation === location" @submit.prevent="confirmRenameStorageLocation" class="flex-1 min-w-[8rem] flex items-center gap-2">
                <input
                  v-model="renameValue"
                  type="text"
                  maxlength="100"
                  :aria-label="`New name for ${location}`"
                  class="flex-1 min-w-0 px-2 py-1 bg-bg-card border border-border rounded text-text focus:outline-none focus:border-accent"
                  @keydown.esc.prevent="cancelRenameStorageLocation"
                />
                <button type="submit" :disabled="!renameValue.trim() || renamingBusy" class="text-xs text-accent hover:underline disabled:opacity-50">{{ renamingBusy ? 'Saving...' : 'Save' }}</button>
                <button type="button" @click="cancelRenameStorageLocation" class="text-xs text-text-muted hover:text-text">Cancel</button>
              </form>
              <span v-else class="flex-1 min-w-[8rem] text-text">{{ location }}</span>
              <button v-if="renamingLocation !== location" type="button" @click="startRenameStorageLocation(location)" class="text-xs text-text-muted hover:text-accent transition-colors" :aria-label="`Rename ${location}`">Rename</button>
              <label class="inline-flex items-center gap-1 text-xs">
                Rows
                <input type="number" min="1" max="12" :value="storageLayouts[location]?.rows ?? ''" @input="setLayoutDimension(location, 'rows', $event)" class="w-16 px-2 py-1 bg-bg-card border border-border rounded text-text" />
              </label>
              <label class="inline-flex items-center gap-1 text-xs">
                Columns
                <input type="number" min="1" max="12" :value="storageLayouts[location]?.columns ?? ''" @input="setLayoutDimension(location, 'columns', $event)" class="w-16 px-2 py-1 bg-bg-card border border-border rounded text-text" />
              </label>
              <button type="button" @click="removeStorageLocation(location)" class="text-text-muted hover:text-danger transition-colors" :aria-label="`Remove ${location}`">×</button>
            </div>
            <p class="text-xs text-text-muted">Set rows and columns (e.g. 2 × 6) to arrange watches in this location on the Storage page.</p>
          </div>
          <p v-else class="text-sm text-text-muted mb-3">No storage locations defined yet.</p>
          <form @submit.prevent="addStorageLocation" class="flex gap-2 mb-3">
            <input
              v-model="newStorageLocation"
              maxlength="100"
              placeholder="e.g. Watch box, Safe, Winder"
              class="flex-1 px-4 py-3 bg-bg-surface border border-border rounded-lg text-text placeholder:text-text-muted focus:outline-none focus:border-accent transition-colors"
            />
            <button
              type="submit"
              :disabled="!newStorageLocation.trim()"
              class="px-4 py-2 bg-bg-surface border border-border text-text text-sm font-medium rounded-lg hover:border-accent/50 transition-colors disabled:opacity-50"
            >
              Add
            </button>
          </form>
          <div class="flex items-center gap-3">
            <button
              type="button"
              @click="saveStorageLocations"
              :disabled="savingStorageLocations"
              class="px-4 py-2 bg-accent hover:bg-accent-hover text-bg text-sm font-medium rounded-lg transition-colors disabled:opacity-50"
            >
              {{ savingStorageLocations ? 'Saving...' : 'Save' }}
            </button>
            <p v-if="storageLocationsMsg" class="text-sm" :class="storageLocationsMsg.includes('Error') ? 'text-danger' : 'text-success'">{{ storageLocationsMsg }}</p>
          </div>
        </div>

        <div class="mt-5 pt-5 border-t border-border">
          <h4 class="text-sm font-medium text-text-secondary mb-3">Collection Links</h4>
          <RouterLink
            to="/retired"
            class="inline-flex items-center px-4 py-2 bg-bg-surface border border-border text-text text-sm font-medium rounded-lg hover:border-accent/50 transition-colors whitespace-nowrap"
          >
            Former Watches
          </RouterLink>
        </div>
      </section>

      <!-- Sharing Section -->
      <section class="bg-bg-card border border-border rounded-xl p-4">
        <h3 class="text-lg font-medium text-text mb-4">Sharing</h3>
        <p class="text-sm text-text-secondary mb-3">
          A public link to your wish list, for anyone you send it to — no account needed. It stays current as you add
          watches, and you can revoke it at any time.
        </p>
        <button
          type="button"
          class="inline-flex items-center px-4 py-2 bg-bg-surface border border-border text-text text-sm font-medium rounded-lg hover:border-accent/50 transition-colors whitespace-nowrap"
          @click="showWishlistShare = true"
        >
          Share Wish List
        </button>
      </section>

      <!-- Password Section -->
      <section class="bg-bg-card border border-border rounded-xl p-4">
        <h3 class="text-lg font-medium text-text mb-4">Change Password</h3>
        <form @submit.prevent="handlePasswordChange" class="space-y-3">
          <input
            v-model="currentPassword"
            type="password"
            placeholder="Current password"
            class="w-full px-4 py-3 bg-bg-surface border border-border rounded-lg text-text placeholder:text-text-muted focus:outline-none focus:border-accent transition-colors"
          />
          <input
            v-model="newPassword"
            type="password"
            placeholder="New password (min 8 characters)"
            class="w-full px-4 py-3 bg-bg-surface border border-border rounded-lg text-text placeholder:text-text-muted focus:outline-none focus:border-accent transition-colors"
          />
          <div class="flex items-center gap-3">
            <button
              type="submit"
              :disabled="!currentPassword || newPassword.length < 8 || savingPassword"
              class="px-4 py-2 bg-accent hover:bg-accent-hover text-bg text-sm font-medium rounded-lg transition-colors disabled:opacity-50"
            >
              {{ savingPassword ? 'Changing...' : 'Change Password' }}
            </button>
            <p v-if="passwordMsg" class="text-sm" :class="passwordMsg.includes('Error') ? 'text-danger' : 'text-success'">{{ passwordMsg }}</p>
          </div>
        </form>
      </section>

      <!-- Linked Accounts Section -->
      <section class="bg-bg-card border border-border rounded-xl p-4">
        <h3 class="text-lg font-medium text-text mb-4">Linked Sign-in Accounts</h3>

        <div v-if="oidcProviders.length === 0" class="text-sm text-text-muted">No OIDC providers are enabled.</div>
        <div v-else class="space-y-3">
          <div v-for="provider in oidcProviders" :key="provider.provider" class="flex items-center justify-between gap-3 p-3 bg-bg-surface border border-border rounded-lg">
            <div>
              <p class="text-sm text-text">{{ provider.displayName }}</p>
              <p class="text-xs text-text-muted">
                <span v-if="linkedOidc(provider.provider)">Linked as {{ linkedOidc(provider.provider)?.email }}</span>
                <span v-else>Not linked</span>
              </p>
            </div>
            <button
              v-if="linkedOidc(provider.provider)"
              @click="handleUnlinkOidc(provider.provider)"
              class="px-3 py-1.5 text-danger text-xs border border-danger/50 rounded-lg hover:bg-danger/10 transition-colors"
            >
              Unlink
            </button>
            <button
              v-else
              @click="handleLinkOidc(provider.provider)"
              class="px-3 py-1.5 bg-bg-card border border-border text-xs text-text rounded-lg hover:border-accent/50 transition-colors"
            >
              Link
            </button>
          </div>
        </div>
        <p v-if="oidcMsg" class="text-sm mt-3" :class="oidcMsg.includes('Error') ? 'text-danger' : 'text-success'">{{ oidcMsg }}</p>
      </section>

      <!-- API Keys Section -->
      <section class="bg-bg-card border border-border rounded-xl p-4">
        <h3 class="text-lg font-medium text-text mb-4">API Keys</h3>

        <p class="text-sm text-text-muted mb-4">
          Read only can look but not change anything. Add to wish list lets an assistant add a watch to your wish list over MCP, and nothing else.
          AI agents lets it run the AI agents over MCP. Read + write can add, edit and delete anything, for apps that update your collection. Change a key's access below without replacing it.
        </p>
        <p v-if="keyMsg" class="text-sm text-danger mb-4" role="alert">{{ keyMsg }}</p>

        <div v-if="newlyCreatedKey" class="mb-4 p-3 bg-success/10 border border-success/30 rounded-lg">
          <p class="text-sm text-success font-medium mb-1">Key created — copy it now, it won't be shown again:</p>
          <code class="text-sm text-text break-all">{{ newlyCreatedKey }}</code>
        </div>

        <div v-if="apiKeys.length === 0" class="text-sm text-text-muted mb-4">No API keys yet.</div>
        <div v-else class="space-y-2 mb-4">
          <div v-for="key in apiKeys" :key="key.id" class="flex flex-wrap items-center justify-between gap-2 p-3 bg-bg-surface border border-border rounded-lg">
            <div class="min-w-0">
              <p class="text-sm text-text break-words">{{ key.name }}</p>
              <p class="text-xs text-text-muted">{{ key.prefix }}… · Created {{ formatInstant(key.createdAt, { year: 'numeric', month: 'numeric', day: 'numeric' }) }}</p>
            </div>
            <div class="flex items-center gap-2">
              <select
                :value="key.scopes ?? 'read'"
                :aria-label="`Access for ${key.name}`"
                class="min-w-0 px-3 py-1.5 bg-bg-card border border-border rounded-lg text-text text-xs focus:outline-none focus:border-accent transition-colors"
                @change="handleKeyAccess(key, ($event.target as HTMLSelectElement).value)"
              >
                <option v-for="option in keyAccessOptions(key.scopes ?? 'read')" :key="option.value" :value="option.value">{{ option.label }}</option>
              </select>
              <button
                @click="handleDeleteApiKey(key.id)"
                class="px-3 py-1.5 text-danger text-xs border border-danger/50 rounded-lg hover:bg-danger/10 transition-colors"
              >
                Revoke
              </button>
            </div>
          </div>
        </div>

        <form @submit.prevent="handleCreateApiKey" class="flex flex-wrap gap-2">
          <input
            v-model="newKeyName"
            placeholder="Key name"
            aria-label="Key name"
            class="flex-1 basis-48 min-w-0 px-4 py-3 bg-bg-surface border border-border rounded-lg text-text placeholder:text-text-muted focus:outline-none focus:border-accent transition-colors"
          />
          <select
            v-model="newKeyScopes"
            aria-label="Key access"
            class="min-w-0 px-3 py-3 bg-bg-surface border border-border rounded-lg text-text focus:outline-none focus:border-accent transition-colors"
          >
            <option v-for="option in keyAccessOptions('read')" :key="option.value" :value="option.value">{{ option.label }}</option>
          </select>
          <button
            type="submit"
            :disabled="!newKeyName || creatingKey"
            class="whitespace-nowrap px-4 py-2 bg-accent hover:bg-accent-hover text-bg text-sm font-medium rounded-lg transition-colors disabled:opacity-50"
          >
            {{ creatingKey ? 'Creating...' : 'Create Key' }}
          </button>
        </form>
      </section>

      <!-- Data Export/Import Section -->
      <section class="bg-bg-card border border-border rounded-xl p-4">
        <h3 class="text-lg font-medium text-text mb-4">Data</h3>
        <div class="flex flex-wrap gap-3">
          <button
            @click="handleExport"
            :disabled="exporting"
            class="px-4 py-2 bg-accent hover:bg-accent-hover text-bg text-sm font-medium rounded-lg transition-colors disabled:opacity-50"
          >
            {{ exporting ? 'Exporting...' : 'Download Backup (.zip)' }}
          </button>
          <label class="px-4 py-2 bg-bg-surface border border-border text-text text-sm font-medium rounded-lg hover:border-accent/50 transition-colors cursor-pointer">
            {{ importing ? 'Restoring...' : 'Restore Backup (.zip)' }}
            <input type="file" accept=".zip,application/zip" class="hidden" @change="handleImport" :disabled="importing" />
          </label>
        </div>
        <p v-if="dataMsg" class="text-sm mt-3" :class="dataMsg.includes('Error') ? 'text-danger' : 'text-success'">{{ dataMsg }}</p>
        <ExternalImportPanel />
      </section>
    </div>
  </div>
    <ShareWishlistModal v-if="showWishlistShare" @close="showWishlistShare = false" />
</template>

<script setup lang="ts">
import { ref, onMounted } from 'vue'
import type { ApiKey, LinkedOidcProvider, OidcProvider, OidcProviderPublic, StorageLayout, StorageSettings } from '@/types'
import { api } from '@/services/api'
import { useAuthStore } from '@/stores/auth'
import LabelsSettingsSection from '@/components/common/LabelsSettingsSection.vue'
import { useTheme, THEMES, THEME_LABELS, BASE_THEMES, MUSEUM_THEMES, type ThemeMode } from '@/stores/theme'
import { usePreferences, type SortOption } from '@/stores/preferences'
import { currentDateKey, formatInstant } from '@/utils/dateTime'
import ShareWishlistModal from '@/components/common/ShareWishlistModal.vue'
import ExternalImportPanel from '@/components/common/ExternalImportPanel.vue'

const showWishlistShare = ref(false)

const authStore = useAuthStore()
const theme = useTheme()
const preferences = usePreferences()
const loading = ref(true)
const profileImage = ref<string | null>(null)

const themeGroups = [
  { label: 'Standard', themes: BASE_THEMES },
  { label: 'Museum', themes: MUSEUM_THEMES },
]

// System shows half dark, half light, like the device it follows.
function swatchFor(id: ThemeMode): readonly string[] {
  if (id === 'system') return [THEMES.dark.swatch[0], THEMES.light.swatch[0]]
  return THEMES[id].swatch
}

const collectionSortOptions: { value: Exclude<SortOption, 'priority'>; label: string }[] = [
  { value: 'dateAdded', label: 'Date Added' },
  { value: 'brand', label: 'Brand' },
  { value: 'lastWorn', label: 'Last Worn' },
  { value: 'timesWorn', label: 'Most Worn' },
]

const wishlistSortOptions: { value: SortOption; label: string }[] = [
  { value: 'priority', label: 'Priority' },
  { value: 'dateAdded', label: 'Date Added' },
  { value: 'brand', label: 'Brand' },
]

const storageLocations = ref<string[]>([])
const storageLayouts = ref<Record<string, { rows?: number; columns?: number }>>({})
const newStorageLocation = ref('')
const savingStorageLocations = ref(false)
const storageLocationsMsg = ref('')
const savedStorageLocations = ref<string[]>([])
const renamingLocation = ref<string | null>(null)
const renameValue = ref('')
const renamingBusy = ref(false)

// Profile
const newUsername = ref('')
const savingUsername = ref(false)
const usernameMsg = ref('')
const avatarMsg = ref('')

// Password
const currentPassword = ref('')
const newPassword = ref('')
const savingPassword = ref(false)
const passwordMsg = ref('')

// OIDC
const oidcProviders = ref<OidcProviderPublic[]>([])
const linkedOidcProviders = ref<LinkedOidcProvider[]>([])
const oidcMsg = ref('')

// API Keys
const apiKeys = ref<ApiKey[]>([])
const newKeyName = ref('')
const newKeyScopes = ref('read')
const keyMsg = ref('')
const creatingKey = ref(false)
const newlyCreatedKey = ref('')

// Data
const exporting = ref(false)
const importing = ref(false)
const dataMsg = ref('')

onMounted(async () => {
  try {
    const [meResp, keysResp, oidcProvidersResp, linkedOidcResp] = await Promise.all([
      api.get<{ username: string; email: string; profileImage?: string; storageLocations: string[]; storageLayouts?: Record<string, StorageLayout> }>('/api/auth/me'),
      api.get<ApiKey[]>('/api/apikeys'),
      api.get<OidcProviderPublic[]>('/api/auth/oidc/providers'),
      api.get<LinkedOidcProvider[]>('/api/auth/oidc/linked'),
    ])
    newUsername.value = meResp.data.username
    profileImage.value = meResp.data.profileImage || null
    storageLocations.value = [...(meResp.data.storageLocations || [])]
    storageLayouts.value = { ...(meResp.data.storageLayouts || {}) }
    savedStorageLocations.value = [...storageLocations.value]
    apiKeys.value = keysResp.data
    oidcProviders.value = oidcProvidersResp.data
    linkedOidcProviders.value = linkedOidcResp.data
  } finally {
    loading.value = false
  }
})

function addStorageLocation() {
  const location = newStorageLocation.value.trim()
  if (!location) return
  if (!storageLocations.value.some(l => l.toLowerCase() === location.toLowerCase())) {
    storageLocations.value = [...storageLocations.value, location]
  }
  newStorageLocation.value = ''
  storageLocationsMsg.value = ''
}

function removeStorageLocation(location: string) {
  storageLocations.value = storageLocations.value.filter(l => l !== location)
  storageLayouts.value = Object.fromEntries(
    Object.entries(storageLayouts.value).filter(([name]) => name !== location),
  )
  storageLocationsMsg.value = ''
}

function startRenameStorageLocation(location: string) {
  renamingLocation.value = location
  renameValue.value = location
  storageLocationsMsg.value = ''
}

function cancelRenameStorageLocation() {
  renamingLocation.value = null
  renameValue.value = ''
}

function applyLocalRename(from: string, to: string) {
  storageLocations.value = storageLocations.value.map(l => (l === from ? to : l))
  storageLayouts.value = Object.fromEntries(
    Object.entries(storageLayouts.value).map(([name, layout]) => [name === from ? to : name, layout]),
  )
}

// Saved locations are renamed on the server immediately so the watches stored there move
// with them; locations only added locally are renamed in place and saved with the list.
async function confirmRenameStorageLocation() {
  const from = renamingLocation.value
  const to = renameValue.value.trim()
  if (!from || !to) return
  if (to === from) {
    cancelRenameStorageLocation()
    return
  }
  if (storageLocations.value.some(l => l !== from && l.toLowerCase() === to.toLowerCase())) {
    storageLocationsMsg.value = `Error: a location named "${to}" already exists`
    return
  }

  if (!savedStorageLocations.value.includes(from)) {
    applyLocalRename(from, to)
    cancelRenameStorageLocation()
    return
  }

  renamingBusy.value = true
  try {
    const { data } = await api.put<StorageSettings>('/api/auth/storage-locations/rename', { from, to })
    applyLocalRename(from, to)
    savedStorageLocations.value = [...data.storageLocations]
    storageLocationsMsg.value = `Renamed "${from}" to "${to}"`
    cancelRenameStorageLocation()
  } catch (e) {
    const apiError = (e as { response?: { data?: { error?: string } } }).response?.data?.error
    storageLocationsMsg.value = `Error renaming location${apiError ? `: ${apiError}` : ''}`
  } finally {
    renamingBusy.value = false
  }
}

function setLayoutDimension(location: string, dimension: 'rows' | 'columns', event: Event) {
  const parsed = parseInt((event.target as HTMLInputElement).value, 10)
  const value = Number.isFinite(parsed) ? Math.min(12, Math.max(1, parsed)) : undefined
  storageLayouts.value = {
    ...storageLayouts.value,
    [location]: { ...storageLayouts.value[location], [dimension]: value },
  }
  storageLocationsMsg.value = ''
}

async function saveStorageLocations() {
  savingStorageLocations.value = true
  storageLocationsMsg.value = ''
  const layouts: Record<string, StorageLayout> = {}
  for (const location of storageLocations.value) {
    const layout = storageLayouts.value[location]
    if (layout?.rows && layout?.columns) layouts[location] = { rows: layout.rows, columns: layout.columns }
  }
  try {
    const { data } = await api.put<StorageSettings>('/api/auth/storage-locations', {
      storageLocations: storageLocations.value,
      storageLayouts: layouts,
    })
    storageLocations.value = data.storageLocations
    storageLayouts.value = { ...data.storageLayouts }
    savedStorageLocations.value = [...data.storageLocations]
    storageLocationsMsg.value = 'Locations saved'
  } catch (e) {
    const apiError = (e as { response?: { data?: { error?: string } } }).response?.data?.error
    storageLocationsMsg.value = `Error saving locations${apiError ? `: ${apiError}` : ''}`
  } finally {
    savingStorageLocations.value = false
  }
}

async function handleAvatarUpload(e: Event) {
  const file = (e.target as HTMLInputElement).files?.[0]
  if (!file) return
  avatarMsg.value = ''
  const form = new FormData()
  form.append('file', file)
  try {
    const { data } = await api.post<{ profileImage: string }>('/api/auth/profile-image', form)
    profileImage.value = data.profileImage
    if (authStore.user) authStore.user.profileImage = data.profileImage
    avatarMsg.value = 'Photo updated'
  } catch {
    avatarMsg.value = 'Error uploading photo'
  }
}

async function handleAvatarDelete() {
  if (!confirm('Remove your profile photo?')) return
  avatarMsg.value = ''
  try {
    await api.delete('/api/auth/profile-image')
    profileImage.value = null
    if (authStore.user) authStore.user.profileImage = undefined
    avatarMsg.value = 'Photo removed'
  } catch {
    avatarMsg.value = 'Error removing photo'
  }
}

async function handleUsernameChange() {
  if (!newUsername.value) return
  savingUsername.value = true
  usernameMsg.value = ''
  try {
    await api.post('/api/auth/username', { username: newUsername.value })
    if (authStore.user) authStore.user.username = newUsername.value
    usernameMsg.value = 'Username updated'
  } catch {
    usernameMsg.value = 'Error updating username'
  } finally {
    savingUsername.value = false
  }
}

async function handlePasswordChange() {
  savingPassword.value = true
  passwordMsg.value = ''
  try {
    await api.post('/api/auth/change-password', { currentPassword: currentPassword.value, newPassword: newPassword.value })
    passwordMsg.value = 'Password changed'
    currentPassword.value = ''
    newPassword.value = ''
  } catch {
    passwordMsg.value = 'Error — check your current password'
  } finally {
    savingPassword.value = false
  }
}

function linkedOidc(provider: OidcProvider) {
  return linkedOidcProviders.value.find(p => p.provider === provider)
}

async function handleLinkOidc(provider: OidcProvider) {
  oidcMsg.value = ''
  try {
    const { data } = await api.post<{ url: string }>(`/api/auth/oidc/${provider}/link-url?returnUrl=/settings`)
    window.location.href = data.url
  } catch {
    oidcMsg.value = 'Error starting account link'
  }
}

async function handleUnlinkOidc(provider: OidcProvider) {
  if (!confirm('Unlink this sign-in account?')) return
  oidcMsg.value = ''
  try {
    await api.delete(`/api/auth/oidc/${provider}`)
    linkedOidcProviders.value = linkedOidcProviders.value.filter(p => p.provider !== provider)
    oidcMsg.value = 'Account unlinked'
  } catch {
    oidcMsg.value = 'Error unlinking account'
  }
}

async function handleCreateApiKey() {
  creatingKey.value = true
  newlyCreatedKey.value = ''
  try {
    const { data } = await api.post<{ id: number; name: string; key: string; prefix: string; scopes: string; createdAt: string }>('/api/apikeys', { name: newKeyName.value, scopes: newKeyScopes.value })
    newlyCreatedKey.value = data.key
    apiKeys.value.push({ id: data.id, name: data.name, prefix: data.prefix, scopes: data.scopes, createdAt: data.createdAt })
    newKeyName.value = ''
  } catch {
    /* silent */
  } finally {
    creatingKey.value = false
  }
}

/** The access a key can have. A key made through the API with another mix keeps it listed, so the select shows the truth. */
const KEY_ACCESS = [
  { value: 'read', label: 'Read only' },
  { value: 'read,wishlist', label: 'Read + add to wish list' },
  { value: 'read,agents', label: 'Read + AI agents' },
  { value: 'read,agents,wishlist', label: 'Read + AI agents + add to wish list' },
  { value: 'read,write', label: 'Read + write' },
]
function keyAccessOptions(current: string) {
  return KEY_ACCESS.some(o => o.value === current) ? KEY_ACCESS : [...KEY_ACCESS, { value: current, label: current.replace(/,/g, ' + ') }]
}

async function handleKeyAccess(key: ApiKey, scopes: string) {
  const before = key.scopes ?? 'read'
  key.scopes = scopes
  keyMsg.value = ''
  try {
    await api.patch(`/api/apikeys/${key.id}`, { scopes })
  } catch {
    key.scopes = before
    keyMsg.value = `Couldn't change the access for ${key.name}. Try again; it still has its old access.`
  }
}

async function handleDeleteApiKey(id: number) {
  if (!confirm('Revoke this API key? This cannot be undone.')) return
  try {
    await api.delete(`/api/apikeys/${id}`)
    apiKeys.value = apiKeys.value.filter(k => k.id !== id)
  } catch {
    /* silent */
  }
}

async function handleExport() {
  exporting.value = true
  dataMsg.value = ''
  try {
    const { data } = await api.get('/api/data/export', { responseType: 'blob' })
    const blob = data as Blob
    const url = URL.createObjectURL(blob)
    const a = document.createElement('a')
    a.href = url
    a.download = `watch-collection-${currentDateKey()}.zip`
    a.click()
    URL.revokeObjectURL(url)
    dataMsg.value = 'Export downloaded'
  } catch {
    dataMsg.value = 'Error exporting data'
  } finally {
    exporting.value = false
  }
}

async function handleImport(e: Event) {
  const file = (e.target as HTMLInputElement).files?.[0]
  if (!file || !confirm('Restore this backup? Its watches will be added to your account.')) return
  importing.value = true
  dataMsg.value = ''
  const form = new FormData()
  form.append('file', file)
  try {
    await api.post('/api/data/import', form)
    dataMsg.value = 'Import successful'
  } catch {
    dataMsg.value = 'Error importing data'
  } finally {
    importing.value = false
    ;(e.target as HTMLInputElement).value = ''
  }
}
</script>
