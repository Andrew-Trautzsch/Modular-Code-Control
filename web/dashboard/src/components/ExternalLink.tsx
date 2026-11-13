import { Anchor, Text } from "@mantine/core";
import { IconExternalLink } from "@tabler/icons-react";
import type { ReactNode } from "react";

/** A link that opens in a new tab, or plain text when there's no safe URL for it. */
export function ExternalLink({ href, children, size = "sm" }: { href: string | null; children: ReactNode; size?: string }) {
  if (!href) {
    return <Text span size={size}>{children}</Text>;
  }

  return (
    <Anchor href={href} target="_blank" rel="noopener noreferrer" size={size} style={{ whiteSpace: "nowrap" }}>
      {children} <IconExternalLink size={12} style={{ verticalAlign: "middle" }} />
    </Anchor>
  );
}
