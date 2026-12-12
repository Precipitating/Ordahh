<script setup>
import { ref } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { API_URL, readError } from '../api'

const route = useRoute()
const router = useRouter()

const token = typeof route.query.token === 'string' ? route.query.token : ''
const password = ref('')
const again = ref('')
const busy = ref(false)
const error = ref('')

async function submit() {
        if (busy.value) return
        error.value = ''

        if (password.value !== again.value) {
            error.value = 'The passwords do not match.'
            return
        }

        busy.value = true
        try {
            const response = await fetch(`${API_URL}/api/account/reset-password`, {
                method: 'POST',
                headers: { 'Content-Type': 'application/json' },
                body: JSON.stringify({ token, newPassword: password.value }),
            })
            if (!response.ok) {
                error.value = await readError(response, 'This link is invalid or has expired.')
                return
            }
            router.push({ path: '/account/login', query: { reset: '1' } })
        } catch {
            error.value = 'Could not reach the server.'
        } finally {
            busy.value = false
        }
}
</script>

<template>
    <main class="acct">
        <div class="acct-narrow">
            <h1>Choose a new password</h1>

            <div v-if="!token" class="acct-card">
                <p class="acct-notice acct-notice-error">This link is incomplete.</p>
                <RouterLink to="/account/forgot-password">Request a new link</RouterLink>
            </div>

            <form v-else class="acct-card acct-form" @submit.prevent="submit">
                <label class="acct-field">
                    New password
                    <input v-model="password" type="password" autocomplete="new-password" required />
                    <span class="acct-hint">At least 8 characters, with a letter and a number.</span>
                </label>
                <label class="acct-field">
                    Repeat new password
                    <input v-model="again" type="password" autocomplete="new-password" required />
                </label>

                <p v-if="error" class="acct-notice acct-notice-error">{{ error }}</p>

                <button class="acct-btn acct-btn-primary" :disabled="busy">
                    {{ busy ? 'Saving...' : 'Change password' }}
                </button>
            </form>
        </div>
    </main>
</template>