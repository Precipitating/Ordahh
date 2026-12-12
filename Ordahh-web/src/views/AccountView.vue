<script setup>
import { ref, reactive, onMounted } from 'vue'
import { useRouter } from 'vue-router'
import { useCustomerStore } from '../stores/customer'
import { useCustomerApi } from '../composables/useCustomerApi'
import { readError } from '../api'
import AccountNav from '../components/AccountNav.vue'

const customer = useCustomerStore()
const router = useRouter()
const { customerFetch } = useCustomerApi()

// one { busy, error, message } per form
const newAction = () => reactive({ busy: false, error: '', message: '' })
const verifyAction = newAction()
const profileAction = newAction()
const emailAction = newAction()
const passwordAction = newAction()
const deleteAction = newAction()

const displayName = ref(customer.profile?.displayName ?? '')
const emailForm = reactive({ newEmail: '', password: '' })
const passwordForm = reactive({ current: '', next: '', again: '' })
const confirmingDelete = ref(false)
const deletePassword = ref('')

async function run(action, work) {
        if (action.busy) return
        action.busy = true
        action.error = ''
        action.message = ''
        try {
            await work()
        } catch (e) {
            if (e.name !== 'SessionExpiredError')
                action.error = e instanceof TypeError ? 'Could not reach the server.' : e.message
        } finally {
            action.busy = false
        }
}

async function send(path, body, fallback, method = 'POST') {
        const response = await customerFetch(`/api/account/${path}`, {
            method,
            headers: { 'Content-Type': 'application/json' },
            body: body ? JSON.stringify(body) : undefined,
        })
        if (!response.ok) throw new Error(await readError(response, fallback))
        return response.json()
}

onMounted(async () => {
        await customer.refreshProfile()
        displayName.value = customer.profile?.displayName ?? ''
})

const resendVerification = () => run(verifyAction, async () => {
        verifyAction.message = (await send('resend-verification', null, 'Could not send the email.')).message
})

const saveProfile = () => run(profileAction, async () => {
        customer.setProfile(await send('me', { displayName: displayName.value }, 'Could not save.', 'PUT'))
        profileAction.message = 'Saved.'
})

const changeEmail = () => run(emailAction, async () => {
        const result = await send('change-email',
            { newEmail: emailForm.newEmail, currentPassword: emailForm.password },
            'Could not change the email.')
        emailAction.message = result.message
        emailForm.newEmail = ''
        emailForm.password = ''
})

const changePassword = () => run(passwordAction, async () => {
        if (passwordForm.next !== passwordForm.again) throw new Error('The new passwords do not match.')

        // the old token stops working, so the reply carries a fresh one for this device
        customer.setSession(await send('change-password',
            { currentPassword: passwordForm.current, newPassword: passwordForm.next },
            'Could not change the password.'))

        passwordAction.message = 'Password changed. Other devices have been signed out.'
        passwordForm.current = passwordForm.next = passwordForm.again = ''
})

const deleteAccount = () => run(deleteAction, async () => {
        await send('delete-account', { password: deletePassword.value }, 'Could not delete the account.')
        customer.logout()
        router.push('/')
})
</script>

<template>
    <main class="acct">
        <AccountNav />
        <h1>Your account</h1>

        <div v-if="customer.profile && !customer.profile.emailVerified" class="acct-notice acct-notice-warning">
            <div class="acct-spread">
                <span>Your email address is not confirmed yet. Check your inbox for the link.</span>
                <button class="acct-btn" :disabled="verifyAction.busy" @click="resendVerification">
                    {{ verifyAction.busy ? 'Sending...' : 'Resend email' }}
                </button>
            </div>
            <p v-if="verifyAction.message" style="margin:0.5rem 0 0">{{ verifyAction.message }}</p>
            <p v-if="verifyAction.error" style="margin:0.5rem 0 0">{{ verifyAction.error }}</p>
        </div>

        <section class="acct-card">
            <h2>Profile</h2>
            <p>
                {{ customer.profile?.email }}
                <span class="badge" :class="customer.profile?.emailVerified ? 'badge-success' : 'badge-warning'">
                    {{ customer.profile?.emailVerified ? 'Confirmed' : 'Not confirmed' }}
                </span>
            </p>
            <form class="acct-form" @submit.prevent="saveProfile">
                <label class="acct-field">
                    Name
                    <input v-model="displayName" maxlength="60" required />
                </label>
                <p v-if="profileAction.error" class="acct-notice acct-notice-error">{{ profileAction.error }}</p>
                <p v-if="profileAction.message" class="acct-notice acct-notice-success">{{ profileAction.message }}</p>
                <div><button class="acct-btn acct-btn-primary" :disabled="profileAction.busy">Save name</button></div>
            </form>
        </section>

        <section class="acct-card">
            <h2>Change email</h2>
            <form class="acct-form" @submit.prevent="changeEmail">
                <label class="acct-field">
                    New email
                    <input v-model="emailForm.newEmail" type="email" autocomplete="email" required />
                </label>
                <label class="acct-field">
                    Current password
                    <input v-model="emailForm.password" type="password" autocomplete="current-password" required />
                </label>
                <p class="acct-hint">We send a link to the new address. Your email only changes once you open it.</p>
                <p v-if="emailAction.error" class="acct-notice acct-notice-error">{{ emailAction.error }}</p>
                <p v-if="emailAction.message" class="acct-notice acct-notice-success">{{ emailAction.message }}</p>
                <div><button class="acct-btn acct-btn-primary" :disabled="emailAction.busy">Send confirmation</button></div>
            </form>
        </section>

        <section class="acct-card">
            <h2>Change password</h2>
            <form class="acct-form" @submit.prevent="changePassword">
                <label class="acct-field">
                    Current password
                    <input v-model="passwordForm.current" type="password" autocomplete="current-password" required />
                </label>
                <label class="acct-field">
                    New password
                    <input v-model="passwordForm.next" type="password" autocomplete="new-password" required />
                    <span class="acct-hint">At least 8 characters, with a letter and a number.</span>
                </label>
                <label class="acct-field">
                    Repeat new password
                    <input v-model="passwordForm.again" type="password" autocomplete="new-password" required />
                </label>
                <p v-if="passwordAction.error" class="acct-notice acct-notice-error">{{ passwordAction.error }}</p>
                <p v-if="passwordAction.message" class="acct-notice acct-notice-success">{{ passwordAction.message }}</p>
                <div><button class="acct-btn acct-btn-primary" :disabled="passwordAction.busy">Change password</button></div>
            </form>
        </section>

        <section class="acct-card">
            <h2>Delete account</h2>
            <p class="acct-hint">
                This removes your account and sign-in. Your past orders stay in the restaurant's records
                but are no longer linked to you.
            </p>
            <button v-if="!confirmingDelete" class="acct-btn" @click="confirmingDelete = true">Delete my account</button>
            <form v-else class="acct-form" @submit.prevent="deleteAccount">
                <label class="acct-field">
                    Enter your password to confirm
                    <input v-model="deletePassword" type="password" autocomplete="current-password" required />
                </label>
                <p v-if="deleteAction.error" class="acct-notice acct-notice-error">{{ deleteAction.error }}</p>
                <div class="acct-row">
                    <button class="acct-btn acct-btn-danger" :disabled="deleteAction.busy">Delete permanently</button>
                    <button type="button" class="acct-btn" @click="confirmingDelete = false; deletePassword = ''">Keep my account</button>
                </div>
            </form>
        </section>
    </main>
</template>