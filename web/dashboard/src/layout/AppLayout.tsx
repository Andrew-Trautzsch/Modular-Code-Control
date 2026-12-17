import {
  ActionIcon,
  AppShell,
  Badge,
  Burger,
  Group,
  NavLink,
  Text,
  Title,
  Tooltip,
  useComputedColorScheme,
  useMantineColorScheme,
} from "@mantine/core";
import { useDisclosure } from "@mantine/hooks";
import { IconChartBar, IconEye, IconFlask, IconMoon, IconReportAnalytics, IconSettings, IconStack2, IconSun, IconTool } from "@tabler/icons-react";
import { Link, Outlet, useLocation } from "react-router";
import { useHealth } from "../api/queries";

// `sections`: the paths each entry stays highlighted for (a run belongs under Pipelines).
const navigation = [
  { to: "/instances", label: "Pipelines", icon: IconStack2, sections: ["/instances", "/runs"] },
  { to: "/watches", label: "Watches", icon: IconEye, sections: ["/watches"] },
  { to: "/tools", label: "Tools", icon: IconTool, sections: ["/tools"] },
  { to: "/evaluations", label: "Evaluations", icon: IconChartBar, sections: ["/evaluations"] },
  { to: "/analytics", label: "Analytics", icon: IconReportAnalytics, sections: ["/analytics"] },
  { to: "/experiments", label: "Experiments", icon: IconFlask, sections: ["/experiments", "/improvements"] },
  { to: "/settings", label: "Settings", icon: IconSettings, sections: ["/settings"] },
];

function HealthBadge() {
  const { data } = useHealth();
  if (!data) {
    return null;
  }

  switch (data.state) {
    case "healthy":
      return (
        <Badge color="teal" variant="dot">
          API connected
        </Badge>
      );
    case "database-unreachable":
      return (
        <Tooltip label="The API is up but can't reach PostgreSQL. Is Docker running?">
          <Badge color="orange" variant="dot">
            Database unreachable
          </Badge>
        </Tooltip>
      );
    case "unreachable":
      return (
        <Tooltip label={data.message}>
          <Badge color="red" variant="dot">
            API unreachable
          </Badge>
        </Tooltip>
      );
  }
}

function ColorSchemeToggle() {
  const { setColorScheme } = useMantineColorScheme();
  const scheme = useComputedColorScheme("light", { getInitialValueInEffect: true });
  const next = scheme === "dark" ? "light" : "dark";
  return (
    <ActionIcon variant="default" size="lg" aria-label={`Switch to ${next} mode`} onClick={() => setColorScheme(next)}>
      {scheme === "dark" ? <IconSun size={18} /> : <IconMoon size={18} />}
    </ActionIcon>
  );
}

/** The dashboard's frame: header (API status, color scheme), sidebar navigation, and the current page. */
export function AppLayout() {
  const [opened, { toggle, close }] = useDisclosure();
  const { pathname } = useLocation();

  return (
    <AppShell header={{ height: 56 }} navbar={{ width: 220, breakpoint: "sm", collapsed: { mobile: !opened } }} padding="md">
      <AppShell.Header>
        <Group h="100%" px="md" justify="space-between" wrap="nowrap">
          <Group gap="sm" wrap="nowrap">
            <Burger opened={opened} onClick={toggle} hiddenFrom="sm" size="sm" aria-label="Toggle navigation" />
            <Title order={3}>MCC</Title>
            <Text c="dimmed" size="sm" visibleFrom="xs">
              Modular Code Control
            </Text>
          </Group>
          <Group gap="sm" wrap="nowrap">
            <HealthBadge />
            <ColorSchemeToggle />
          </Group>
        </Group>
      </AppShell.Header>

      <AppShell.Navbar p="xs">
        {navigation.map(({ to, label, icon: Icon, sections }) => (
          <NavLink
            key={to}
            component={Link}
            to={to}
            label={label}
            leftSection={<Icon size={18} stroke={1.6} />}
            active={sections.some((s) => pathname === s || pathname.startsWith(`${s}/`))}
            onClick={close}
          />
        ))}
      </AppShell.Navbar>

      <AppShell.Main>
        <Outlet />
      </AppShell.Main>
    </AppShell>
  );
}
