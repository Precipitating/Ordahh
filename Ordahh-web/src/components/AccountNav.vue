<script setup>
import { useRouter } from 'vue-router'
import { useCustomerStore } from '../stores/customer'

const customer = useCustomerStore()
const router = useRouter()

function signOut() {
        customer.logout()
        router.push('/')
}
</script>

<template>
    <nav class="account-nav">
        <RouterLink to="/">Menu</RouterLink>
        <RouterLink to="/account/orders">My orders</RouterLink>
        <RouterLink to="/account">Account</RouterLink>

        <span v-if="customer.profile" class="who">{{ customer.profile.displayName }}</span>
        <button type="button" class="signout" @click="signOut">Sign out</button>
    </nav>
</template>

<style scoped>
    .account-nav {
        display: flex;
        flex-wrap: wrap;
        align-items: center;
        gap: 0.25rem;
        margin-bottom: 1.25rem;
        padding: 0.4rem 0.6rem;
        background: var(--surface, #ffffff);
        border: 1px solid var(--border, #e7e2da);
        border-radius: 10px;
    }

        .account-nav a {
            padding: 0.4rem 0.8rem;
            border-radius: 6px;
            color: var(--text-muted, #6b6560);
            font-weight: 600;
            text-decoration: none;
        }

            .account-nav a.router-link-exact-active {
                background: var(--accent-soft, #ffedd5);
                color: var(--accent-hover, #9a3412);
            }

    .who {
        margin-left: auto;
        padding: 0 0.5rem;
        color: var(--text-muted, #6b6560);
        font-size: 0.9rem;
    }

    .account-nav .signout {
        min-height: 36px;
        padding: 0.3rem 0.9rem;
        border: 1px solid var(--accent, #c2410c);
        border-radius: 8px;
        background: transparent;
        color: var(--accent, #c2410c);
        font: inherit;
        font-weight: 700;
        cursor: pointer;
    }

        .account-nav .signout:hover {
            background: var(--accent, #c2410c);
            color: var(--on-accent, #ffffff);
        }
</style>