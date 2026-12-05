import { render, screen } from "@testing-library/react";
import { App } from "./App";

describe("App", () => {
  it("renders the empty shell with the product name", () => {
    render(<App />);
    expect(screen.getByRole("heading", { level: 1 })).toHaveTextContent("歡迎使用小帳房");
    expect(screen.getByRole("navigation", { name: "主選單" })).toBeInTheDocument();
    expect(screen.getByRole("status")).toHaveTextContent("單機模式");
  });
});
