import type { AccountProfileRecord } from '@/contracts/generated'

export function AccountAvatar({ account, className = 'size-8 text-[14px]' }: { account: AccountProfileRecord | null; className?: string }) {
  if (account?.avatarDataUri) {
    return <img src={account.avatarDataUri} alt="" draggable={false} className={`shrink-0 rounded-full object-cover ${className}`} />
  }
  return (
    <span
      aria-hidden="true"
      className={`grid shrink-0 place-items-center rounded-full font-semibold ${
        account ? 'bg-[var(--accent)] text-[var(--accent-fg)]' : 'bg-current/12 text-[var(--text-2)]'
      } ${className}`}
    >
      {account ? (Array.from(account.label)[0] ?? '?').toUpperCase() : '?'}
    </span>
  )
}
